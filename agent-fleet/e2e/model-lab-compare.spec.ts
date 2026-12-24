import { expect, test, type Page, type Route } from "@playwright/test";
import { mkdirSync } from "node:fs";
import { join } from "node:path";
import { json, useFleetMocks } from "./support/mock";

useFleetMocks(test);

const MODELS: Record<string, string[]> = {
  "worker-a": ["qwen2.5:7b", "llama3.1:8b", "lab-tuned"],
  "worker-b": ["phi4:14b"],
};
const TASKS = ["lru-cache", "merge-intervals"];
const ID = "0123456789abcdef0123456789abcdef";
const FOLDER = "C:/fleet-checkout";

type Side = {
  model: string;
  tasks: { task: string; runs: number; passedHidden: number; planStatus: string; attempts: number; minutes: number; failureClass: string }[];
  totals: { runs: number; passedHidden: number; minutes: number };
  imported: number;
  duplicates: number;
};

function comparison(overrides: Record<string, unknown>) {
  return {
    id: ID, node: "worker-a", baseline: "llama3.1:8b", candidate: "lab-tuned", tasks: TASKS, repeat: 1,
    status: "running", startedUtc: "2026-12-14T09:00:00Z", finishedUtc: null, error: null, side: "baseline",
    completedRuns: 1, runsPerSide: 2, baselineResult: null, candidateResult: null, outputTail: [],
    ...overrides,
  };
}

const BASELINE: Side = {
  model: "llama3.1:8b",
  tasks: [
    { task: "lru-cache", runs: 1, passedHidden: 0, planStatus: "done", attempts: 3, minutes: 4.2, failureClass: "hidden tests failed" },
    { task: "merge-intervals", runs: 1, passedHidden: 1, planStatus: "done", attempts: 2, minutes: 3.1, failureClass: "" },
  ],
  totals: { runs: 2, passedHidden: 1, minutes: 7.3 },
  imported: 2,
  duplicates: 0,
};

const CANDIDATE: Side = {
  model: "lab-tuned",
  tasks: [
    { task: "lru-cache", runs: 1, passedHidden: 1, planStatus: "done", attempts: 2, minutes: 3.9, failureClass: "" },
    { task: "merge-intervals", runs: 1, passedHidden: 1, planStatus: "done", attempts: 2, minutes: 2.8, failureClass: "" },
  ],
  totals: { runs: 2, passedHidden: 2, minutes: 6.7 },
  imported: 2,
  duplicates: 0,
};

/** Answers the model lab routes from memory. A started comparison reads as running once, then as finished. */
async function mockCompare(page: Page, options: { sourceDir?: string | null; history?: unknown[]; started?: unknown } = {}) {
  let sourceDir: string | null = options.sourceDir === undefined ? FOLDER : options.sourceDir;
  let current: unknown[] = options.history ?? [];
  const posts: unknown[] = [];
  const stops: string[] = [];
  let reads = 0;

  await page.route("**/api/model-lab/**", async (route: Route) => {
    const request = route.request();
    const url = new URL(request.url());
    const path = url.pathname.replace("/api/model-lab/", "");
    const method = request.method();

    if (method === "GET" && path === "machines") {
      return json(route, { machines: [{ node: "worker-a", model: "qwen2.5:7b" }, { node: "worker-b", model: "phi4:14b" }] });
    }
    if (method === "GET" && path === "models") {
      return json(route, { models: MODELS[url.searchParams.get("node") ?? ""] ?? [] });
    }
    if (method === "GET" && path === "variants") {
      return json(route, {
        variants: [{ id: "1".padStart(32, "0"), name: "lab-tuned", node: "worker-a", baseModel: "llama3.1:8b", kind: "settings", parameters: { temperature: 0.2 }, system: null, createdUtc: "2026-12-14T08:00:00Z", toolsSupported: true }],
      });
    }
    if (method === "GET" && path === "settings") return json(route, { sourceDir });
    if (method === "PUT" && path === "settings") {
      const body = request.postDataJSON() as { sourceDir: string };
      if (body.sourceDir.includes("missing")) {
        return json(route, { error: "That folder does not hold scripts/Test-CandidateModel.ps1. Choose the Fleet source checkout." }, 400);
      }
      sourceDir = body.sourceDir;
      return json(route, { sourceDir });
    }
    if (method === "GET" && path === "tasks") return json(route, { tasks: TASKS });
    if (method === "GET" && path === "comparisons") return json(route, { comparisons: current });
    if (method === "POST" && path === "comparisons") {
      posts.push(request.postDataJSON());
      current = [options.started ?? comparison({})];
      return json(route, current[0], 202);
    }
    if (method === "GET" && path === `comparisons/${ID}`) {
      reads += 1;
      if (reads >= 2 && (current[0] as { status: string }).status === "running") {
        current = [comparison({ status: "done", side: null, completedRuns: 2, baselineResult: BASELINE, candidateResult: CANDIDATE, finishedUtc: "2026-12-14T09:05:00Z" })];
      }
      return json(route, current[0]);
    }
    if (method === "POST" && path === `comparisons/${ID}/stop`) {
      stops.push(path);
      current = [comparison({ status: "cancelled", side: null, error: "Stopped on request." })];
      return json(route, current[0]);
    }
    return json(route, { error: "Not mocked." }, 404);
  });

  return { posts, stops };
}

test("the source folder is asked for when it is missing, and a folder that lacks the script is refused", async ({ page }) => {
  await mockCompare(page, { sourceDir: null });
  await page.goto("/model-lab");
  await page.getByRole("button", { name: "Compare", exact: true }).click();

  await expect(page.getByRole("heading", { name: "Set the Fleet source folder" })).toBeVisible();
  await page.getByRole("textbox", { name: "Source folder" }).fill("C:/missing");
  await page.getByRole("button", { name: "Save folder" }).click();
  await expect(page.getByRole("alert").filter({ hasText: "does not hold" })).toContainText("scripts/Test-CandidateModel.ps1");

  await page.getByRole("textbox", { name: "Source folder" }).fill(FOLDER);
  await page.getByRole("button", { name: "Save folder" }).click();
  await expect(page.getByRole("heading", { name: "Compare two models" })).toBeVisible();
  await expect(page.getByText("Source folder:")).toContainText(FOLDER);
});

test("a comparison runs with progress, then shows the side-by-side table and totals", async ({ page }) => {
  const lab = await mockCompare(page);
  await page.goto("/model-lab");
  await page.getByRole("button", { name: "Compare", exact: true }).click();

  await expect(page.getByText("One run of a task is weak evidence", { exact: false })).toBeVisible();
  await expect(page.getByRole("combobox", { name: "Before (baseline)" })).toHaveValue("qwen2.5:7b");
  await page.getByRole("combobox", { name: "After (candidate)" }).selectOption("lab-tuned");
  await expect(page.getByRole("combobox", { name: "Before (baseline)" })).toHaveValue("llama3.1:8b");

  await page.getByRole("button", { name: "Start comparison", exact: true }).click();
  await expect(page.getByRole("status")).toContainText("Running the baseline: 1 of 2 runs done.");
  await expect(page.getByRole("button", { name: "Stop", exact: true })).toBeVisible();

  await expect(page.getByRole("status")).toHaveCount(0, { timeout: 10000 });
  const table = page.getByRole("region", { name: "Side-by-side results" });
  const lru = table.locator("tbody tr").filter({ hasText: "lru-cache" });
  await expect(lru).toContainText("0 of 1");
  await expect(lru).toContainText("1 of 1");
  await expect(lru).toContainText("hidden tests failed");
  await expect(table.locator("tfoot")).toContainText("1 of 2");
  await expect(table.locator("tfoot")).toContainText("2 of 2");
  await expect(table.locator("tfoot")).toContainText("7.3 min");
  await expect(page.getByText("A single comparison does not rank the models.", { exact: false })).toBeVisible();

  expect(lab.posts).toEqual([
    { node: "worker-a", baseline: "llama3.1:8b", candidate: "lab-tuned", tasks: TASKS, repeat: 1 },
  ]);
});

test("a running comparison can be stopped and says so", async ({ page }) => {
  const lab = await mockCompare(page);
  await page.goto("/model-lab");
  await page.getByRole("button", { name: "Compare", exact: true }).click();
  await page.getByRole("button", { name: "Start comparison", exact: true }).click();
  await expect(page.getByRole("button", { name: "Stop", exact: true })).toBeVisible();

  await page.getByRole("button", { name: "Stop", exact: true }).click();

  await expect(page.getByText("Stopped on request. Results of the sides that finished are kept.")).toBeVisible();
  expect(lab.stops).toHaveLength(1);
});

test("a failed comparison shows the reason and the script's last lines", async ({ page }) => {
  await mockCompare(page, {
    history: [comparison({
      status: "failed", side: null, error: "The candidate run wrote no results (exit code 3).",
      outputTail: ["starting the candidate backend", "error: the model is not loaded"],
    })],
  });
  await page.goto("/model-lab");
  await page.getByRole("button", { name: "Compare", exact: true }).click();

  await expect(page.locator(".ml-notice-error").filter({ hasText: "wrote no results" })).toBeVisible();
  await expect(page.getByLabel("The last lines the script wrote")).toContainText("error: the model is not loaded");
});

const shots = join(process.cwd(), "test-results", "model-lab");

for (const width of [1280, 390]) {
  test(`the compare results at ${width}px`, async ({ page }) => {
    await mockCompare(page, {
      history: [comparison({ status: "done", side: null, completedRuns: 2, baselineResult: BASELINE, candidateResult: CANDIDATE })],
    });
    await page.addInitScript(() => localStorage.setItem("agent-fleet.theme.v1", "light"));
    await page.setViewportSize({ width, height: 900 });
    await page.goto("/model-lab");
    await page.getByRole("button", { name: "Compare", exact: true }).click();
    await expect(page.getByRole("region", { name: "Side-by-side results" })).toBeVisible();
    mkdirSync(shots, { recursive: true });
    await page.screenshot({ path: join(shots, `model-lab-compare-${width}.png`), fullPage: true });
    const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
    expect(overflow).toBeLessThanOrEqual(0);
  });
}
