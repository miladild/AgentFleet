import { expect, test, type Page } from "@playwright/test";
import { machinesInventory, machinesStatus } from "./support/machinesFixture";
import { routeJson, useFleetMocks } from "./support/mock";

useFleetMocks(test);

test.beforeEach(async ({ page }) => {
  await routeJson(page, "**/api/logs?*", { file: "backend.log", lines: [] });
  await routeJson(page, "**/api/plans", []);
  await routeJson(page, "**/api/contexts/*", {}, 404);
  await routeJson(page, "**/api/fleet-status", machinesStatus);
});

async function openPage(page: Page) {
  await page.addInitScript(() => {
    if (!localStorage.getItem("agent-fleet.layout.v1")) localStorage.setItem("agent-fleet.layout.v1", "workbench");
  });
  await page.goto("/");
  await expect(page.getByTestId("copilot-add-menu-button")).toBeVisible();
}

test("clicking a model name opens every machine with that machine's model in focus", async ({ page }) => {
  await routeJson(page, "**/api/machines*", machinesInventory);
  await openPage(page);

  const modelButton = page.getByRole("button", { name: "model-y on worker-a: show machines, graphics cards and models" });
  await modelButton.click();

  const dialog = page.getByRole("dialog", { name: "Compare machines" });
  await expect(dialog).toBeVisible();
  // The clicked model gets focus and is marked.
  await expect(dialog.locator('li[data-model="model-y"]')).toBeFocused();
  await expect(dialog.locator('li[data-model="model-y"]')).toHaveAttribute("data-focused", "true");

  // Every machine is there, at a glance and as a card.
  const overview = dialog.getByRole("navigation", { name: "Machines at a glance" });
  for (const name of ["hub", "worker-a", "worker-b", "worker-c"]) {
    await expect(overview.getByRole("button", { name: new RegExp(`^${name}`) })).toBeVisible();
    await expect(dialog.getByRole("heading", { name, exact: true })).toBeVisible();
  }

  // Escape closes it and focus goes back to the model name.
  await page.keyboard.press("Escape");
  await expect(dialog).toBeHidden();
  await expect(modelButton).toBeFocused();
});

test("each model shows its fit against the machine's memory in words, the fleet's model is marked and a missing one is flagged", async ({ page }) => {
  await routeJson(page, "**/api/machines*", machinesInventory);
  await openPage(page);
  await page.getByRole("button", { name: "Compare machines" }).click();
  const dialog = page.getByRole("dialog", { name: "Compare machines" });

  const hub = dialog.getByRole("region", { name: "hub" });
  await expect(hub.getByText("Example GPU 16G")).toBeVisible();
  await expect(hub.locator('li[data-model="small:4b"]')).toContainText("Fits in VRAM");
  await expect(hub.locator('li[data-model="model-x"]')).toContainText("Spills into RAM");
  await expect(hub.locator('li[data-model="model-x"]')).toContainText("Fleet uses: hub");

  const worker = dialog.getByRole("region", { name: "worker-a" });
  await expect(worker.locator('li[data-model="huge:120b"]')).toContainText("Too big");
  await expect(worker.getByRole("list", { name: "Configured but not installed" })).toContainText("eyes is set to use model-v");
  // The fleet's model comes first.
  await expect(worker.locator("li[data-model]").filter({ hasNot: page.locator(".mx-missing-row") }).nth(1)).toHaveAttribute("data-model", "model-y");

  const blind = dialog.getByRole("region", { name: "worker-b" });
  await expect(blind.getByText("Hardware unknown")).toBeVisible();
  await expect(blind.locator('li[data-model="model-z"]')).toContainText("Fit unknown");

  const down = dialog.getByRole("region", { name: "worker-c" });
  await expect(down.getByText("Not reachable")).toBeVisible();
  await expect(down.getByText("Ollama did not answer within 5 seconds.")).toBeVisible();
  await expect(down.getByText("Reading the graphics card and memory...")).toBeVisible();
});

test("the refresh button asks the backend to read the hardware again", async ({ page }) => {
  const asked: string[] = [];
  await page.route("**/api/machines*", (route) => {
    asked.push(new URL(route.request().url()).search);
    return route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(machinesInventory) });
  });
  await openPage(page);
  await page.getByRole("button", { name: "Compare machines" }).click();
  await page.getByRole("dialog", { name: "Compare machines" }).getByRole("button", { name: "Refresh" }).click();

  await expect.poll(() => asked.includes("?refresh=true")).toBe(true);
});

test("when the backend cannot be reached the panel says so", async ({ page }) => {
  await routeJson(page, "**/api/machines*", { error: "Could not reach the backend. Is it running?" }, 502);
  await openPage(page);
  await page.getByRole("button", { name: "Compare machines" }).click();

  await expect(page.getByRole("dialog", { name: "Compare machines" }).getByRole("alert")).toContainText("Could not reach the fleet backend");
});

test("in a narrow window the panel fits without sideways scrolling", async ({ page }) => {
  await page.setViewportSize({ width: 420, height: 800 });
  await routeJson(page, "**/api/machines*", machinesInventory);
  await openPage(page);
  // The fleet pane is a drawer in a narrow window; the panel opens over it.
  await page.getByRole("button", { name: "Fleet panel" }).click();
  await page.getByRole("button", { name: "model-y on worker-a: show machines, graphics cards and models" }).click();

  const dialog = page.getByRole("dialog", { name: "Compare machines" });
  await expect(dialog.locator('li[data-model="model-y"]')).toBeFocused();
  await expect(dialog.getByRole("heading", { name: "worker-a", exact: true })).toBeVisible();
  const body = dialog.locator(".mx-body");
  const overflow = await body.evaluate((element) => element.scrollWidth - element.clientWidth);
  expect(overflow).toBeLessThanOrEqual(1);
});
