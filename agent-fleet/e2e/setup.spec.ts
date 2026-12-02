import { expect, test } from "@playwright/test";
import type { Page } from "@playwright/test";
import { baseConfig } from "./support/fixtures";
import { json, routeJson, useFleetMocks } from "./support/mock";

useFleetMocks(test);

async function openOllamaVersionsWith(page: Page, answers: { versions?: unknown; updates?: unknown }) {
  const pageErrors: string[] = [];
  page.on("pageerror", (error) => pageErrors.push(error.message));
  if (answers.versions !== undefined) {
    await routeJson(page, "**/api/setup/ollama-versions", answers.versions);
  }
  if (answers.updates !== undefined) {
    await routeJson(page, "**/api/setup/ollama-updates", answers.updates);
  }
  await page.goto("/");
  await page.getByRole("button", { name: "Config", exact: true }).click();
  await page.getByRole("button", { name: /^Setup/ }).click();
  await expect(page.getByText("Ollama versions", { exact: true })).toBeVisible();
  return pageErrors;
}

test("shows an error state, not a crash, when the Ollama versions answer has no machines list", async ({ page }) => {
  const pageErrors = await openOllamaVersionsWith(page, {
    versions: { latest: null, planRunning: false, updateRunning: false },
  });

  await expect(page.getByText("Could not read the Ollama versions from the backend.", { exact: true })).toBeVisible();
  await expect(page.getByRole("button", { name: "Update all" })).toBeDisabled();
  expect(pageErrors).toEqual([]);
});

test("a machine with missing list fields still renders its row", async ({ page }) => {
  const pageErrors = await openOllamaVersionsWith(page, {
    versions: {
      latest: { version: "0.13.0", publishedAtUtc: null, checkedAtUtc: "2026-11-25T10:00:00Z" },
      machines: [{ url: "http://192.0.2.10:11434/", answers: true, version: "0.12.0", canUpdate: false, upToDate: false, blockedReason: null }],
      planRunning: false,
      updateRunning: false,
    },
  });

  await expect(page.getByText("Version 0.12.0", { exact: true })).toBeVisible();
  expect(pageErrors).toEqual([]);
});

test("a jobs answer that is not a list does not crash the Ollama versions panel", async ({ page }) => {
  const pageErrors = await openOllamaVersionsWith(page, {
    versions: { latest: null, machines: [], planRunning: false, updateRunning: false },
    updates: { error: "not a list" },
  });

  await expect(page.getByText("No Ollama machine is configured.", { exact: true })).toBeVisible();
  expect(pageErrors).toEqual([]);
});

test("a machine card shows count-only work results and the shared check appears in setup", async ({ page }) => {
  await page.route("**/api/lab/scorecards**", async (route) => {
    await json(route, {
      models: [{
        node: "worker-a", model: "model-y", stepsWorked: 6, stepsDoneOnOwn: 4,
        rescuedByNode: { hub: 2 }, parksByFailureSignature: { check: 1 },
      }],
      infrastructureRoundsByNode: { "worker-a": 2 },
      skippedButCountedDoneByNode: { "worker-a": 1 },
      truncatedPlans: 1,
    });
  });
  await page.route("**/api/setup", async (route) => {
    await json(route, {
      ready: true,
      firstRun: false,
      checks: [{ id: "model-results", area: "machines", status: "fail", title: "Model results", detail: "4 of 5 last week, 1 of 6 this week on model-y." }],
      suggestions: [],
      hub: { hostname: "localhost", addresses: ["127.0.0.1"] },
      hardware: { ramGb: 64, gpu: null, vramGb: 0, freeDiskGb: null },
    });
  });

  await page.goto("/");
  await page.getByRole("button", { name: "Config", exact: true }).click();
  await page.getByRole("button", { name: /^Machines/ }).click();
  const workerCard = page.getByRole("textbox", { name: "Name" }).nth(1).locator("xpath=ancestor::div[contains(@class, 'bg-neutral-800/60')][1]");
  const workLine = workerCard.getByText(/^Work last 7 days:/);
  await expect(workLine).toContainText("4 of 6 steps on its own, 1 parked");
  await expect(workLine).toContainText("Rescued by the hub 2 · infrastructure problems 2 · skipped 1");
  await expect(workLine).toContainText("Some long plans were cut.");
  await expect(workLine).not.toContainText("%");

  await page.getByRole("button", { name: /^Setup/ }).click();
  // The setup check's own heading: the same words can also be on the page as a list item, depending on what has loaded.
  await expect(page.getByRole("paragraph").filter({ hasText: /^Model results$/ })).toBeVisible();
  await expect(page.getByText("4 of 5 last week, 1 of 6 this week on model-y.", { exact: true })).toBeVisible();
});

test("the Setup model list replaces a static fit claim when measurement says it does not fit", async ({ page }) => {
  await page.route("**/api/fleet-config", async (route) => {
    const config = JSON.parse(JSON.stringify(baseConfig));
    config.nodes[0].url = "http://localhost:11434/v1";
    await json(route, config);
  });
  await page.route("**/api/setup", async (route) => {
    await json(route, {
      ready: true,
      firstRun: false,
      checks: [],
      suggestions: [{ model: "model-x", downloadGb: 6, why: "Fits in 6 GB.", recommended: true }],
      hub: { hostname: "localhost", addresses: ["127.0.0.1"] },
      hardware: { ramGb: 64, gpu: "graphics card", vramGb: 6, freeDiskGb: null },
    });
  });
  await page.route("**/api/lab/fit/latest?node=hub", async (route) => {
    await json(route, {
      node: "hub",
      model: "model-x",
      results: [],
      recommendation: { context: 16384, doesNotFullyFit: true, reason: "Measured result." },
      measuredAtUtc: "2026-10-05T00:00:00Z",
      stale: false,
      staleReason: null,
    });
  });

  await page.goto("/");
  await page.getByRole("button", { name: "Config", exact: true }).click();
  await expect(page.getByText(/Measured on this computer: 16K does not fully fit on the graphics card\./)).toBeVisible();
  await expect(page.getByText("Fits in 6 GB.", { exact: true })).toHaveCount(0);
});

test("the Setup tab turns the weekly measurement on and shows an open regression", async ({ page }) => {
  await page.route("**/api/lab/weekly", (route) => json(route, {
    enabled: false,
    dayOfWeek: "sunday",
    startHour: 2,
    hours: 4,
    nextWindowStartUtc: null,
    lastRunUtc: "2026-10-11T12:00:00Z",
    nodes: [{
      name: "worker-a",
      model: "model-y",
      lastMeasuredUtc: "2026-10-11T12:00:00Z",
      regression: { since: "2026-10-11T12:00:00Z", summary: "the recommended context went from 16384 to 12288" },
    }],
  }));

  await page.goto("/");
  await page.getByRole("button", { name: "Config", exact: true }).click();

  await expect(page.getByText(/^Regression since /)).toContainText("the recommended context went from 16384 to 12288.");
  const checkbox = page.getByRole("checkbox", { name: /Measure the workers once a week/ });
  await expect(checkbox).not.toBeChecked();
  const saveRequest = page.waitForRequest((request) => request.url().endsWith("/api/fleet-config") && request.method() === "PUT");
  await checkbox.check();
  const body = (await saveRequest).postDataJSON();

  expect(body).toEqual({ weeklyProbe: { enabled: true, dayOfWeek: "sunday", startHour: 2, hours: 4 } });
  await expect(page.getByText("Saved. The workers are measured once a week, inside the window.")).toBeVisible();
  await expect(checkbox).toBeChecked();
  await expect(page.getByRole("combobox", { name: "Window length" })).toHaveValue("4");
});
