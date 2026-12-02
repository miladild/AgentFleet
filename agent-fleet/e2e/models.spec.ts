import { expect, test } from "@playwright/test";
import { baseConfig } from "./support/fixtures";
import { json, routeJson, useFleetMocks } from "./support/mock";

useFleetMocks(test);

test("a worker context-fit measurement shows progress and can be cancelled", async ({ page }) => {
  await page.goto("/");
  await page.getByRole("button", { name: "Config", exact: true }).click();
  await page.getByRole("button", { name: /^Machines/ }).click();
  const workerCard = page.getByRole("textbox", { name: "Name" }).nth(1).locator("xpath=ancestor::div[contains(@class, 'bg-neutral-800/60')][1]");

  await expect(workerCard).toContainText("Fit not measured yet.");
  await expect(workerCard).toContainText("Speed only, not coding skill.");
  console.log("Fit card before measurement DOM:", await workerCard.evaluate((element) => element.outerHTML));
  const startRequest = page.waitForRequest((request) => request.url().endsWith("/api/lab/fit") && request.method() === "POST");
  await workerCard.getByRole("button", { name: "Measure", exact: true }).click();
  expect((await startRequest).postDataJSON()).toEqual({ node: "worker-a" });

  const panel = workerCard.getByRole("region", { name: "Context fit measurement" });
  await expect(panel).toContainText("16K — ◉ Measuring");
  await expect(panel.getByRole("progressbar", { name: "Context fit measurement progress" })).toHaveAttribute("aria-valuemax", "4");
  await panel.getByRole("button", { name: "Cancel measuring" }).click();
  await expect(panel).toContainText("Measurement cancelled: Stopped.");
});

test("a vision machine without history says there is no plan record", async ({ page }) => {
  await page.route("**/api/fleet-config", async (route) => {
    const config = JSON.parse(JSON.stringify(baseConfig));
    config.nodes.push({
      name: "vision-node", url: "http://vision-node.example.test/v1", model: "model-vision",
      purpose: "visual tasks", tier: null, vision: true, fallback: false, caveman: "off", ponytail: "off",
    });
    await json(route, config);
  });
  await page.route("**/api/lab/scorecards**", async (route) => {
    await json(route, { models: [], truncatedPlans: 0 });
  });

  await page.goto("/");
  await page.getByRole("button", { name: "Config", exact: true }).click();
  await page.getByRole("button", { name: /^Machines/ }).click();
  const visionCard = page.getByRole("textbox", { name: "Name" }).nth(2).locator("xpath=ancestor::div[contains(@class, 'bg-neutral-800/60')][1]");
  await expect(visionCard.getByText("Work last 7 days: no plan record.", { exact: true })).toBeVisible();
});

test("a newly added machine shows its unmeasured fit line and measure action", async ({ page }) => {
  await page.goto("/");
  await page.getByRole("button", { name: "Config", exact: true }).click();
  await page.getByRole("button", { name: /^Machines/ }).click();

  await page.getByPlaceholder("worker.example.test").fill("worker-new.example.test");
  await page.getByRole("button", { name: "Connect", exact: true }).click();
  await page.getByRole("button", { name: "model-new", exact: false }).click();
  const saveRequest = page.waitForRequest((request) => request.url().endsWith("/api/fleet-config") && request.method() === "PUT");
  await page.getByRole("button", { name: "Add and save", exact: true }).click();
  const saved = (await saveRequest).postDataJSON();
  expect(saved.nodes.some((node: { name: string; model: string }) => node.name === "worker2" && node.model === "model-new")).toBe(true);

  const newCard = page.getByRole("textbox", { name: "Name" }).nth(2).locator("xpath=ancestor::div[contains(@class, 'bg-neutral-800/60')][1]");
  await expect(newCard).toContainText("Fit not measured yet.");
  await expect(newCard.getByRole("button", { name: "Measure", exact: true })).toBeVisible();
});

test("the hub measurement asks first, offers its result, and prints a save conflict", async ({ page }) => {
  await page.goto("/");
  await page.getByRole("button", { name: "Config", exact: true }).click();
  await page.getByRole("button", { name: /^Machines/ }).click();
  const hubCard = page.getByRole("textbox", { name: "Name" }).nth(0).locator("xpath=ancestor::div[contains(@class, 'bg-neutral-800/60')][1]");

  await hubCard.getByRole("button", { name: "Measure", exact: true }).click();
  await expect(hubCard).toContainText(/Loads .* on this computer\. It usually takes a few minutes and stops itself after 20 minutes; graphics-heavy apps may slow down\./);
  const startRequest = page.waitForRequest((request) => request.url().endsWith("/api/lab/fit") && request.method() === "POST");
  await hubCard.getByRole("button", { name: "Measure now", exact: true }).click();
  expect((await startRequest).postDataJSON()).toEqual({ node: "hub", confirmHub: true });

  const panel = hubCard.getByRole("region", { name: "Context fit measurement" });
  await expect(panel).toContainText("16K — ✓ Measured");
  await expect(panel).toContainText("Suggest 16K (now 32K).");
  console.log("Fit card after measurement DOM:", await hubCard.evaluate((element) => element.outerHTML));
  const patchRequest = page.waitForRequest((request) => request.url().endsWith("/api/fleet-config/nodes/hub/context") && request.method() === "PATCH");
  await panel.getByRole("button", { name: "Use 16K and save", exact: true }).click();
  expect((await patchRequest).postDataJSON()).toEqual({ contextLength: 16384, ifVersion: "fixture-version-1" });
  await expect(panel).toContainText("The settings changed since you opened them. Reload and try again.");
  await expect(panel.getByRole("button", { name: "Reload", exact: true })).toBeVisible();
});

test("a machine on this computer that is not the hub asks before it is measured", async ({ page }) => {
  await page.route("**/api/lab/fit", async (route) => {
    const request = route.request();
    if (request.method() !== "POST" || request.postDataJSON().confirmHub) return route.fallback();
    return json(route, { reason: "Measuring this computer needs confirmation.", needsConfirmation: true }, 409);
  });

  await page.goto("/");
  await page.getByRole("button", { name: "Config", exact: true }).click();
  await page.getByRole("button", { name: /^Machines/ }).click();
  const workerCard = page.getByRole("textbox", { name: "Name" }).nth(1).locator("xpath=ancestor::div[contains(@class, 'bg-neutral-800/60')][1]");

  await workerCard.getByRole("button", { name: "Measure", exact: true }).click();
  await expect(workerCard).toContainText("Loads model-y on this computer. It usually takes a few minutes and stops itself after 20 minutes; graphics-heavy apps may slow down.");
  await expect(workerCard).not.toContainText("Measuring this computer needs confirmation.");
  const startRequest = page.waitForRequest((request) => request.url().endsWith("/api/lab/fit") && request.method() === "POST" && request.postDataJSON().confirmHub === true);
  await workerCard.getByRole("button", { name: "Measure now", exact: true }).click();
  expect((await startRequest).postDataJSON()).toEqual({ node: "worker-a", confirmHub: true });
  await expect(workerCard.getByRole("region", { name: "Context fit measurement" })).toContainText("◉ Measuring");
});

test("the Models tab lists the mocked counts in the order given and tags a machine with too few runs", async ({ page }) => {
  await routeJson(page, "**/api/lab/models", {
    days: null,
    groups: [
      { node: "worker-a", model: "model-y", runs: 7, doneAndCorrect: 5, falseAccepts: 1, parked: 1, timedOut: 0, errors: 0, tasks: ["early-close", "slugify"], tooFew: false, lastRunUtc: "2026-10-12T09:30:00Z" },
      { node: "hub", model: "model-x", runs: 3, doneAndCorrect: 2, falseAccepts: 0, parked: 0, timedOut: 1, errors: 0, tasks: ["slugify"], tooFew: true, lastRunUtc: "2026-10-13T08:00:00Z" },
    ],
    imports: [],
  });

  await page.goto("/");
  await page.getByRole("button", { name: "Config", exact: true }).click();
  await page.getByRole("button", { name: "Models", exact: true }).click();

  const table = page.getByRole("table", { name: "Counts by machine and model" });
  await expect(table.locator("tbody th")).toHaveText(["worker-a", "hub"]);
  await expect(table.locator("tbody tr").nth(0)).not.toContainText("too few to judge");
  await expect(table.locator("tbody tr").nth(0)).toContainText("12 Oct 2026, 09:30 UTC");
  await expect(table.locator("tbody tr").nth(1)).toContainText("too few to judge");
});

test("the Models tab posts one import with the typed model and prints what the backend kept", async ({ page }) => {
  const resultsText = `${JSON.stringify({ planId: "plan-1", task: "slugify", status: "done", hiddenPass: true, models: "hub" })}\n${JSON.stringify({ planId: "plan-2", task: "slugify", status: "blocked", hiddenPass: false, models: "hub" })}\n`;
  await routeJson(page, "**/api/lab/results/import", { imported: 2, duplicates: 1, skipped: 0, models: ["model-x"] });

  await page.goto("/");
  await page.getByRole("button", { name: "Config", exact: true }).click();
  await page.getByRole("button", { name: "Models", exact: true }).click();

  const section = page.getByRole("region", { name: "Import a benchmark run" });
  await section.getByLabel("results.jsonl (required)").setInputFiles({
    name: "results.jsonl",
    mimeType: "application/x-ndjson",
    buffer: Buffer.from(resultsText),
  });
  await section.getByLabel("Model on hub").fill("model-x");
  await section.getByLabel("Label (optional)").fill("standard tier, worker only");

  const importRequest = page.waitForRequest((request) => request.url().endsWith("/api/lab/results/import") && request.method() === "POST");
  await section.getByRole("button", { name: "Import", exact: true }).click();
  const body = (await importRequest).postDataJSON();

  expect(body.resultsJsonl).toBe(resultsText);
  expect(body.models).toEqual({ hub: "model-x" });
  expect(body.label).toBe("standard tier, worker only");
  expect(body.run).toBeUndefined();
  await expect(section.getByText("Imported 2 runs. 1 run was already stored and not added again.", { exact: true })).toBeVisible();
});
