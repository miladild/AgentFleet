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

const SETTINGS = { epochs: 3, maxSteps: 0, learningRate: 0.0002, maxSeqLength: 2048, loraRank: 16, batchSize: 2, compression: "q4_k_m", includeBaseline: true };

/** A running job with everything a run can report. */
const RICH: Job = job({
  name: "support-tone", step: 90, elapsedSeconds: 1500, loss: 0.82, run: { kind: "trained", number: 2, count: 2 }, rowsDropped: 3, settings: SETTINGS,
  lossHistory: Array.from({ length: 90 }, (_, index) => ({ step: index + 1, loss: 0.7 + 1.9 * Math.exp(-index / 22) + 0.08 * Math.sin(index) })),
});

/** A job that ran out of graphics memory, with the change that helps. */
const FAILED: Job = job({
  id: "3".repeat(32), name: "big-run", status: "failed", step: 0, loss: null, error: "CUDA out of memory.", createdUtc: "2026-12-12T10:00:00Z", finishedUtc: "2026-12-12T10:10:00Z",
  run: { kind: "trained", number: 2, count: 2 }, settings: SETTINGS, failureTail: ["loading the model", "CUDA out of memory."],
  suggestion: { code: "out-of-memory", text: "The examples took more memory than the card has. Shorter examples need less.", changes: { maxSeqLength: 1024, batchSize: 1 } },
});

/** Answers the training routes and the compare routes it hands over to. Stops and deletes change the job list. */
async function mockTraining(page: Page, options: { jobs?: Job[] } = {}) {
  const jobs: Job[] = options.jobs ?? [];
  const stops: string[] = [];
  const deletes: string[] = [];
  let ask: Record<string, unknown> | null = null;
  let registers = 0;
  let reads = 0;

  await page.route("**/api/model-lab/**", async (route: Route) => {
    const request = route.request();
    const url = new URL(request.url());
    const path = url.pathname.replace("/api/model-lab/", "");
    const method = request.method();

    if (method === "GET" && path === "training/bases") {
      return json(route, { bases: BASES, environment: { ready: true, problem: null } });
    }
    if (method === "GET" && path === "datasets") return json(route, { datasets: DATASETS });
    if (method === "GET" && path === "training") return json(route, { jobs });
    if (method === "POST" && path === `training/${DONE_ID}/register`) {
      // The first request finds Ollama off. The second one adds the model, which is there at the second read of the job.
      registers += 1;
      if (registers === 1) return json(route, { error: "Ollama is off. Start Ollama first." }, 409);
      const index = jobs.findIndex((entry) => entry.id === DONE_ID);
      jobs[index] = { ...jobs[index], status: "running", stage: "registering", error: null };
      return json(route, jobs[index], 202);
    }
    if (method === "GET" && path === `training/${DONE_ID}`) {
      reads += 1;
      const index = jobs.findIndex((entry) => entry.id === DONE_ID);
      if (reads > 1) jobs[index] = DONE;
      return json(route, jobs[index]);
    }
    const action = /^training\/([0-9a-f]{32})(\/stop)?$/.exec(path);
    if (action && method === "POST" && action[2]) {
      stops.push(action[1]);
      const index = jobs.findIndex((entry) => entry.id === action[1]);
      if (index >= 0) jobs[index] = { ...jobs[index], status: "stopped", finishedUtc: "2026-12-14T09:05:00Z" };
      return json(route, jobs[index]);
    }
    if (path === `training/${DONE_ID}/ask`) {
      if (method === "GET") return json(route, { ask });
      ask = {
        jobId: DONE_ID, status: "done", error: null, question: (request.postDataJSON() as { question: string }).question,
        baseline: { model: "qwen2.5-base", text: "Please contact support for refund information.", seconds: 4 },
        trained: { model: "lab-helpful", text: "Hi! You get your money back within 5 days. Anything else?", seconds: 5 },
      };
      return json(route, ask, 202);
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

  return { stops, deletes };
}

test("a finished model that is not in Ollama yet can be added with a button", async ({ page }) => {
  const kept = { ...DONE, models: [], notAdded: ["lab-helpful"], error: "Ollama could not list its models." };
  await mockTraining(page, { jobs: [kept] });
  await page.goto("/model-lab");
  await page.getByRole("button", { name: "Results", exact: true }).click();

  const run = page.locator("li.lr-card").filter({ hasText: "helpful-run" });
  await expect(run).toContainText("The model is finished, but not in Ollama yet");
  await expect(run).toContainText("Ollama could not list its models.");
  await expect(run).not.toContainText("This run made no taught model.");

  await run.getByRole("button", { name: "Add to Ollama" }).click();
  await expect(run.getByRole("alert")).toContainText("Ollama is off. Start Ollama first.");

  await run.getByRole("button", { name: "Add to Ollama" }).click();
  await expect(run).toContainText("The file is large, so this can take some minutes.");
  await expect(run).toContainText("Your model is in Ollama on this computer", { timeout: 15_000 });
  await expect(run.getByRole("button", { name: "Add to Ollama" })).toHaveCount(0);
});

test("a running job shows its progress, and can be stopped and deleted", async ({ page }) => {
  const lab = await mockTraining(page, { jobs: [job({})] });
  await page.goto("/model-lab");
  await page.getByRole("button", { name: "Results", exact: true }).click();

  const run = page.locator("li.lr-card").filter({ hasText: "my-run" });
  await expect(run).toContainText("Step 40 of 200");
  await expect(run).toContainText("loss, lower is closer): 1.23");
  await expect(run.getByRole("progressbar", { name: "Steps of learning done" })).toBeVisible();

  await run.getByRole("button", { name: "Stop", exact: true }).click();
  expect(lab.stops).toEqual([]);
  await run.getByRole("button", { name: "Stop", exact: true }).click();
  await expect(run).toContainText("You stopped this run");
  expect(lab.stops).toEqual([RUN_ID]);

  await run.getByRole("button", { name: "Delete", exact: true }).click();
  await expect(run).toContainText("Delete my-run from this list?");
  await run.getByRole("button", { name: "Delete", exact: true }).click();
  await expect(page.getByText("No runs yet.")).toBeVisible();
  expect(lab.deletes).toEqual([RUN_ID]);
});

test("a finished run opens the Compare section with its base and its trained model picked", async ({ page }) => {
  await mockTraining(page, { jobs: [DONE] });
  await page.goto("/model-lab");
  await page.getByRole("button", { name: "Results", exact: true }).click();

  const done = page.locator("li.lr-card").filter({ hasText: "helpful-run" });
  await expect(done).toContainText("It cannot use tools.");
  await done.getByRole("button", { name: "Set up the benchmark" }).click();

  await expect(page.getByRole("heading", { name: "Compare two models" })).toBeVisible();
  await expect(page.getByRole("combobox", { name: "Before (baseline)" })).toHaveValue("qwen2.5-base");
  await expect(page.getByRole("combobox", { name: "After (candidate)" })).toHaveValue("lab-helpful");
});

test("both models answer one question without names, and the choice shows which was which", async ({ page }) => {
  await mockTraining(page, { jobs: [DONE] });
  await page.goto("/model-lab");
  await page.getByRole("button", { name: "Results", exact: true }).click();
  await page.getByLabel("Your question").fill("How do I get a refund?");
  await page.getByRole("button", { name: "Ask both" }).click();
  await expect(page.getByRole("region", { name: "Answer A" })).toBeVisible();
  await expect(page.getByText("lab-helpful, answered", { exact: false })).toHaveCount(0);

  const first = await page.getByRole("region", { name: "Answer A" }).innerText();
  await page.getByRole("button", { name: "Answer A", exact: true }).click();
  await expect(page.getByText(first.includes("money back") ? "You chose your model" : "You chose the untouched copy", { exact: false })).toBeVisible();
});

test("a failed run says what to change, and fills in the next recipe with it", async ({ page }) => {
  await mockTraining(page, { jobs: [FAILED] });
  await page.goto("/model-lab");
  await page.getByRole("button", { name: "Results", exact: true }).click();
  await expect(page.getByRole("heading", { name: "The graphics card ran out of memory" })).toBeVisible();
  await page.getByRole("button", { name: "Use these settings" }).click();

  const making = page.locator("#ml-section-make");
  await expect(making.getByText("Filled in from big-run, with the suggested changes.")).toBeVisible();
  await expect(making.getByText("Step 5 of 5")).toBeVisible();
  await making.getByRole("button", { name: "Workbench", exact: true }).click();
  await expect(making.getByRole("button", { name: /^1,024 tokens/ })).toBeVisible();
  await expect(making.getByRole("button", { name: /^big-run-2/ })).toBeVisible();
});

for (const width of [1280, 390]) {
  for (const theme of ["dark", "light"] as const) {
    test(`the results at ${width}px in ${theme} theme`, async ({ page }) => {
      await mockTraining(page, { jobs: [RICH, FAILED, DONE] });
      await page.addInitScript((choice) => localStorage.setItem("agent-fleet.theme.v1", choice), theme);
      await page.setViewportSize({ width, height: 900 });
      await page.goto("/model-lab");
      await page.getByRole("button", { name: "Results", exact: true }).click();
      await expect(page.locator("html")).toHaveAttribute("data-theme", theme);
      await expect(page.getByRole("heading", { name: "Runs and results" })).toBeVisible();
      for (const name of ["big-run", "helpful-run"]) {
        const head = page.getByRole("button", { name: new RegExp(`^${name}`) });
        if ((await head.getAttribute("aria-expanded")) === "false") await head.click();
      }
      await page.getByLabel("Your question").fill("How do I get a refund?");
      const height = await page.locator(".ml-page").evaluate((element) => element.scrollHeight);
      await page.setViewportSize({ width, height: Math.max(900, height) });

      const shots = join(process.cwd(), "test-results", "model-lab");
      mkdirSync(shots, { recursive: true });
      await page.screenshot({ path: join(shots, `model-lab-training-${width}-${theme}.png`), fullPage: true });
      const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
      expect(overflow).toBeLessThanOrEqual(0);
    });
  }
}
