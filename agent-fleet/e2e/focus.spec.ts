import { expect, test, type Page } from "@playwright/test";
import { routeJson, useFleetMocks } from "./support/mock";

useFleetMocks(test);

const STORAGE_KEY = "agent-fleet.layout.v1";

const sessions = [
  { id: "s-1", title: "Fix the forecast test", createdAtUtc: "2026-09-27T00:00:00.000Z", updatedAtUtc: "2026-09-27T00:00:00.000Z", messageCount: 4 },
  { id: "s-2", title: "Review the health check", createdAtUtc: "2026-09-26T00:00:00.000Z", updatedAtUtc: "2026-09-26T00:00:00.000Z", messageCount: 2 },
];

test.beforeEach(async ({ page }) => {
  await routeJson(page, "**/api/logs?*", { file: "backend.log", lines: [] });
  await routeJson(page, "**/api/plans", []);
  await routeJson(page, "**/api/contexts/*", {}, 404);
});

async function openFocus(page: Page) {
  await page.addInitScript(
    ([key, value]) => {
      if (!localStorage.getItem(key)) localStorage.setItem(key, value);
    },
    [STORAGE_KEY, "focus"],
  );
  await page.goto("/");
  await expect(page.locator("html")).toHaveAttribute("data-layout", "focus");
  await expect(page.getByTestId("copilot-add-menu-button")).toBeVisible();
}

test("Ctrl+K opens the command menu, and Escape closes it", async ({ page }) => {
  await openFocus(page);
  await page.keyboard.press("Control+k");
  const menu = page.getByRole("dialog", { name: "Command menu" });
  await expect(menu).toBeVisible();
  await expect(page.getByRole("combobox", { name: "Search or run a command" })).toBeFocused();

  await page.keyboard.press("Escape");
  await expect(menu).toBeHidden();
});

test("the command button in the top bar opens the same menu", async ({ page }) => {
  await openFocus(page);
  await page.getByRole("button", { name: "Search or run a command (Ctrl+K)" }).click();
  await expect(page.getByRole("dialog", { name: "Command menu" })).toBeVisible();
  await page.keyboard.press("Escape");
  await expect(page.getByRole("dialog", { name: "Command menu" })).toBeHidden();
});

test("typing filters the commands and Enter runs the selected one", async ({ page }) => {
  await openFocus(page);
  await page.keyboard.press("Control+k");
  const input = page.getByRole("combobox", { name: "Search or run a command" });
  await input.fill("theme: light");
  await expect(page.getByRole("option")).toHaveCount(1);
  await input.press("Enter");

  await expect(page.getByRole("dialog", { name: "Command menu" })).toBeHidden();
  await expect(page.locator("html")).toHaveAttribute("data-theme-choice", "light");
});

test("a panel command opens its panel from the menu", async ({ page }) => {
  await openFocus(page);
  await page.keyboard.press("Control+k");
  await page.getByRole("combobox", { name: "Search or run a command" }).fill("context of this chat");
  await page.getByRole("option", { name: /Context of this chat/ }).click();
  await expect(page.getByRole("dialog", { name: "Context of this chat" })).toBeVisible();
  await page.keyboard.press("Escape");
  await expect(page.getByRole("dialog", { name: "Context of this chat" })).toBeHidden();
});

test("the start screen lists the latest chats and opens the full list", async ({ page }) => {
  await routeJson(page, "**/api/sessions", sessions);
  await openFocus(page);
  await expect(page.getByRole("heading", { name: "Pick up where you left off" })).toBeVisible();
  await expect(page.getByRole("button", { name: /Fix the forecast test/ })).toBeVisible();

  await page.getByRole("button", { name: "All 2 chats" }).click();
  await expect(page.getByRole("dialog", { name: "Sessions" })).toBeVisible();
  await expect(page.getByRole("textbox", { name: "Search sessions" })).toBeVisible();
});

const waitingPlans = ["Search a stock by name or symbol", "Price alerts on the board", "Saved locations"].map((title, index) => ({
  id: `plan-${index}`,
  title,
  status: "blocked",
  stepsDone: 1,
  stepsTotal: 4,
  updatedUtc: new Date().toISOString(),
}));

for (const size of [{ width: 1280, height: 600 }, { width: 390, height: 700 }]) {
  test(`at ${size.width} by ${size.height} the start screen lies above the message box, in order, and scrolls`, async ({ page }) => {
    await routeJson(page, "**/api/sessions", sessions);
    await routeJson(page, "**/api/plans", waitingPlans);
    await page.setViewportSize(size);
    await openFocus(page);
    await expect(page.getByRole("heading", { name: "Pick up where you left off" })).toBeAttached();

    const box = async (selector: string) => (await page.locator(selector).first().boundingBox())!;
    const scroll = await box(".fleet-home-scroll");
    const input = await box(".fleet-home-input");
    const status = await box(".focus-status");
    // The project folder is part of the start screen, not under the message box.
    const folder = page.getByRole("textbox", { name: "Project folder" });
    expect(await folder.evaluate((node) => node.closest(".fleet-home-scroll") !== null)).toBe(true);
    // Nothing overlaps: the scrolling start screen ends where the message box starts, and that ends above the status line.
    expect(scroll.y + scroll.height).toBeLessThanOrEqual(input.y + 1);
    expect(input.y + input.height).toBeLessThanOrEqual(status.y + 1);
    // What does not fit is reached by scrolling the start screen.
    await page.getByRole("button", { name: "Write a script" }).scrollIntoViewIfNeeded();
    const last = (await page.getByRole("button", { name: "Write a script" }).boundingBox())!;
    expect(last.y + last.height).toBeLessThanOrEqual(input.y + 1);
  });
}

for (const width of [390, 800]) {
  test(`the status line fits a ${width} pixel window, Config included`, async ({ page }) => {
    await page.setViewportSize({ width, height: 700 });
    await openFocus(page);
    const config = page.getByRole("button", { name: "Config", exact: true });
    await expect(config).toBeVisible();
    const box = (await config.boundingBox())!;
    expect(box.x + box.width).toBeLessThanOrEqual(width);
    const status = page.locator(".focus-status");
    expect(await status.evaluate((node) => node.scrollWidth - node.clientWidth)).toBeLessThanOrEqual(0);
  });
}
