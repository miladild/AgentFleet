import { expect, test, type Page, type Route } from "@playwright/test";
import { mkdirSync } from "node:fs";
import { join } from "node:path";
import { json, useFleetMocks } from "./support/mock";

useFleetMocks(test);

const DATASET_ID = "d".repeat(32);
const DONE_ID = "1".repeat(32);
const RUN_ID = "2".repeat(32);
const FOLDER = "C:/fleet-checkout";

const BASES = [
  { id: "qwen2.5-7b-base", stockModel: "qwen2.5:7b", note: "Fits the GPU of this computer." },
  { id: "llama3.1-8b-base", stockModel: "llama3.1:8b", note: "Supports tools." },
];
const DATASETS = [{ id: DATASET_ID, name: "Helpful answers", examples: 1200, createdUtc: "2026-12-01T10:00:00Z" }];
const MODELS: Record<string, string[]> = { "worker-a": ["qwen2.5:7b", "qwen2.5-base", "lab-helpful"] };

type Job = Record<string, unknown> & { id: string; status: string };

function job(overrides: Record<string, unknown>): Job {
  return {
    id: RUN_ID, name: "my-run", baseModel: "qwen2.5-7b-base", stockModel: "qwen2.5:7b", datasetId: DATASET_ID,
    status: "running", stage: "training", step: 40, totalSteps: 200, loss: 1.234, error: null,
    createdUtc: "2026-12-14T09:00:00Z", finishedUtc: null, models: [], ...overrides,
  } as Job;
}

const DONE: Job = job({
  id: DONE_ID, name: "helpful-run", status: "done", stage: "done", step: 200, totalSteps: 200, loss: 0.412,
  createdUtc: "2026-12-13T10:00:00Z", finishedUtc: "2026-12-13T12:00:00Z",
  models: [
    { kind: "baseline", name: "qwen2.5-base", toolsSupported: true },
    { kind: "trained", name: "lab-helpful", toolsSupported: false },
  ],
});

/** Answers the training routes and the compare routes it hands over to. Starts and stops change the job list. */
async function mockTraining(page: Page, options: { ready?: boolean; problem?: string | null; jobs?: Job[] } = {}) {
  const jobs: Job[] = options.jobs ?? [];
  const posts: unknown[] = [];
  const stops: string[] = [];
  const deletes: string[] = [];
  const ready = options.ready ?? true;

  await page.route("**/api/model-lab/**", async (route: Route) => {
    const request = route.request();
    const url = new URL(request.url());
    const path = url.pathname.replace("/api/model-lab/", "");
    const method = request.method();

    if (method === "GET" && path === "training/bases") {
      return json(route, { bases: BASES, environment: { ready, problem: ready ? null : options.problem ?? null } });
    }
    if (method === "GET" && path === "datasets") return json(route, { datasets: DATASETS });
    if (method === "GET" && path === "training") return json(route, { jobs });
    if (method === "POST" && path === "training") {
      const body = request.postDataJSON() as { name: string };
      posts.push(body);
      const created = job({ name: body.name, id: RUN_ID });
      jobs.unshift(created);
      return json(route, created, 202);
    }
    const action = /^training\/([0-9a-f]{32})(\/stop)?$/.exec(path);
    if (action && method === "POST" && action[2]) {
      stops.push(action[1]);
      const index = jobs.findIndex((entry) => entry.id === action[1]);
      if (index >= 0) jobs[index] = { ...jobs[index], status: "stopped", finishedUtc: "2026-12-14T09:05:00Z" };
      return json(route, jobs[index]);
    }
    if (action && method === "DELETE") {
      deletes.push(action[1]);
      const index = jobs.findIndex((entry) => entry.id === action[1]);
      if (index >= 0) jobs.splice(index, 1);
      return route.fulfill({ status: 204 });
    }

    // The Compare tab, which the done job's button opens with its two models picked.
    if (method === "GET" && path === "machines") return json(route, { machines: [{ node: "worker-a", model: "qwen2.5:7b" }] });
    if (method === "GET" && path === "models") return json(route, { models: MODELS[url.searchParams.get("node") ?? ""] ?? [] });
    if (method === "GET" && path === "variants") return json(route, { variants: [] });
    if (method === "GET" && path === "settings") return json(route, { sourceDir: FOLDER });
    if (method === "GET" && path === "tasks") return json(route, { tasks: ["lru-cache"] });
    if (method === "GET" && path === "comparisons") return json(route, { comparisons: [] });

    return json(route, { error: "Not mocked." }, 404);
  });

  return { posts, stops, deletes };
}

test("a run starts from the form, shows its progress, and can be stopped and deleted", async ({ page }) => {
  const lab = await mockTraining(page);
  await page.goto("/model-lab");
  await page.getByRole("button", { name: "Training", exact: true }).click();

  await expect(page.getByText("Training takes the whole GPU of this computer until it finishes or is stopped.")).toBeVisible();
  await expect(page.getByRole("combobox", { name: "Base model" })).toHaveValue("qwen2.5-7b-base");
  await expect(page.getByRole("combobox", { name: "Dataset" })).toContainText("Helpful answers, 1,200 examples");
  await expect(page.getByRole("checkbox", { name: "Also export the untrained base" })).toBeChecked();
  await expect(page.getByRole("button", { name: "Start training" })).toBeDisabled();
  await expect(page.getByText("Enter a name to start.")).toBeVisible();

  await page.getByLabel("Name").fill("my-run");
  await page.getByRole("button", { name: "Start training" }).click();
  expect(lab.posts).toEqual([
    {
      baseModel: "qwen2.5-7b-base", stockModel: "qwen2.5:7b", datasetId: DATASET_ID, name: "my-run",
      epochs: 3, maxSteps: 0, learningRate: 0.0002, maxSeqLength: 2048, includeBaseline: true,
    },
  ]);
  await expect(page.getByRole("status").filter({ hasText: "Started my-run." })).toBeVisible();

  const run = page.locator("li.ml-variant").filter({ hasText: "my-run" });
  await expect(run.getByRole("status")).toHaveText("Training, Step 40 of 200");
  await expect(run).toContainText("Loss 1.234");
  await expect(run.getByLabel("Progress of my-run")).toBeVisible();

  await run.getByRole("button", { name: "Stop", exact: true }).click();
  await expect(run).toContainText("Stopped on request.");
  expect(lab.stops).toEqual([RUN_ID]);

  await run.getByRole("button", { name: "Delete my-run" }).click();
  await expect(run).toContainText("Delete my-run? The models it made are removed from the machine.");
  await run.getByRole("button", { name: "Delete", exact: true }).click();
  await expect(page.getByText("No training runs yet.")).toBeVisible();
  expect(lab.deletes).toEqual([RUN_ID]);
});

test("a finished run opens the Compare tab with its base and its trained model picked", async ({ page }) => {
  await mockTraining(page, { jobs: [DONE] });
  await page.goto("/model-lab");
  await page.getByRole("button", { name: "Training", exact: true }).click();

  const done = page.locator("li.ml-variant").filter({ hasText: "helpful-run" });
  await expect(done).toContainText("Tools supported");
  await expect(done).toContainText("No tools");
  await done.getByRole("button", { name: "Compare with the baseline" }).click();

  await expect(page.getByRole("heading", { name: "Compare two models" })).toBeVisible();
  await expect(page.getByRole("combobox", { name: "Baseline" })).toHaveValue("qwen2.5-base");
  await expect(page.getByRole("combobox", { name: "Candidate" })).toHaveValue("lab-helpful");
});

test("when training is not set up, the page says how to fix it and Start stays off", async ({ page }) => {
  await mockTraining(page, { ready: false, problem: "The WSL distribution is not installed." });
  await page.goto("/model-lab");
  await page.getByRole("button", { name: "Training", exact: true }).click();

  const warning = page.getByRole("alert").filter({ hasText: "not set up" });
  await expect(warning).toContainText("The WSL distribution is not installed.");
  await expect(warning).toContainText("Run scripts/model-lab/setup.sh in WSL");
  await page.getByLabel("Name").fill("my-run");
  await expect(page.getByRole("button", { name: "Start training" })).toBeDisabled();
});

test("an advanced value out of range is named and holds Start off", async ({ page }) => {
  await mockTraining(page);
  await page.goto("/model-lab");
  await page.getByRole("button", { name: "Training", exact: true }).click();

  await page.getByLabel("Name").fill("my-run");
  await page.getByText("Advanced settings").click();
  await page.getByLabel("Epochs").fill("11");
  await expect(page.getByText("Use a whole number from 1 to 10.")).toBeVisible();
  await expect(page.getByRole("button", { name: "Start training" })).toBeDisabled();
  await expect(page.getByText("Fix the marked fields first.")).toBeVisible();
});

for (const width of [1280, 390]) {
  for (const theme of ["dark", "light"] as const) {
    test(`the training tab at ${width}px in ${theme} theme`, async ({ page }) => {
      await mockTraining(page, { jobs: [DONE, job({})] });
      await page.addInitScript((choice) => localStorage.setItem("agent-fleet.theme.v1", choice), theme);
      await page.setViewportSize({ width, height: 900 });
      await page.goto("/model-lab");
      await page.getByRole("button", { name: "Training", exact: true }).click();
      await expect(page.locator("html")).toHaveAttribute("data-theme", theme);
      await expect(page.getByRole("button", { name: "Compare with the baseline" })).toBeVisible();

      const shots = join(process.cwd(), "test-results", "model-lab");
      mkdirSync(shots, { recursive: true });
      await page.screenshot({ path: join(shots, `model-lab-training-${width}-${theme}.png`), fullPage: true });
      const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
      expect(overflow).toBeLessThanOrEqual(0);
    });
  }
}
