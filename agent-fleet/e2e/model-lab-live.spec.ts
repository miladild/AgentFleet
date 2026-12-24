import { expect, test, type Page, type Route } from "@playwright/test";
import { json, useFleetMocks } from "./support/mock";

useFleetMocks(test);

const COMPARISON_ID = "0123456789abcdef0123456789abcdef";
const RUN_ID = "2".repeat(32);
const DATASET_ID = "d".repeat(32);
const FOLDER = "C:/fleet-checkout";

const DATASETS = [{ id: DATASET_ID, name: "Helpful answers", examples: 1200, createdUtc: "2026-12-01T10:00:00Z" }];
const BASES = [{ id: "qwen2.5-7b-base", stockModel: "qwen2.5:7b", note: "Fits the GPU of this computer." }];

type Counters = {
  comparisonReads: number;
  comparisonInFlight: number;
  comparisonMaxInFlight: number;
  trainingList: number;
  trainingOneReads: number;
};

type Options = {
  /** The lab status answer; "missing" leaves the route unanswered, as an older backend does. */
  status?: { busy: boolean; reason: string | null } | "missing";
  comparisons?: Record<string, unknown>[];
  jobs?: Record<string, unknown>[];
  /** How long each single comparison read takes, to show whether reads overlap. */
  comparisonDelayMs?: number;
  /** A running job becomes done after this many single reads of it. */
  finishJobAfterReads?: number;
};

function comparison(overrides: Record<string, unknown>) {
  return {
    id: COMPARISON_ID, node: "worker-a", baseline: "llama3.1:8b", candidate: "lab-tuned", tasks: ["lru-cache"], repeat: 1,
    status: "running", startedUtc: "2026-12-14T09:00:00Z", finishedUtc: null, error: null, side: "baseline",
    completedRuns: 1, runsPerSide: 3, baselineResult: null, candidateResult: null, outputTail: [],
    ...overrides,
  };
}

function side(warmupSeconds: number) {
  return { model: "m", tasks: [], totals: { runs: 1, passedHidden: 1, minutes: 1 }, imported: 1, duplicates: 0, warmupSeconds };
}

function job(overrides: Record<string, unknown>) {
  return {
    id: RUN_ID, name: "my-run", baseModel: "qwen2.5-7b-base", stockModel: "qwen2.5:7b", datasetId: DATASET_ID,
    status: "running", stage: "training", step: 40, totalSteps: 200, loss: 1.234, error: null,
    createdUtc: "2026-12-14T09:00:00Z", finishedUtc: null, models: [], ...overrides,
  };
}

/** Answers the model lab routes. Counts the reads that matter to polling and keeps each job's state between reads. */
async function mockLab(page: Page, options: Options = {}) {
  const comparisons = options.comparisons ?? [];
  const jobs = options.jobs ?? [];
  const counters: Counters = { comparisonReads: 0, comparisonInFlight: 0, comparisonMaxInFlight: 0, trainingList: 0, trainingOneReads: 0 };

  await page.route("**/api/model-lab/**", async (route: Route) => {
    const request = route.request();
    const url = new URL(request.url());
    const path = url.pathname.replace("/api/model-lab/", "");
    const method = request.method();

    if (method === "GET" && path === "status") {
      if (options.status === undefined || options.status === "missing") return json(route, { error: "Not mocked." }, 404);
      return json(route, options.status);
    }
    if (method === "GET" && path === "machines") return json(route, { machines: [{ node: "worker-a", model: "qwen2.5:7b" }] });
    if (method === "GET" && path === "models") return json(route, { models: ["llama3.1:8b", "lab-tuned"] });
    if (method === "GET" && path === "variants") return json(route, { variants: [] });
    if (method === "GET" && path === "settings") return json(route, { sourceDir: FOLDER });
    if (method === "GET" && path === "tasks") return json(route, { tasks: ["lru-cache"] });
    if (method === "GET" && path === "comparisons") return json(route, { comparisons });
    if (method === "GET" && path === `comparisons/${COMPARISON_ID}`) {
      counters.comparisonReads += 1;
      counters.comparisonInFlight += 1;
      counters.comparisonMaxInFlight = Math.max(counters.comparisonMaxInFlight, counters.comparisonInFlight);
      if (options.comparisonDelayMs) await new Promise((done) => setTimeout(done, options.comparisonDelayMs));
      counters.comparisonInFlight -= 1;
      return json(route, comparisons[0] ?? { error: "Not found." }, comparisons[0] ? 200 : 404);
    }
    if (method === "GET" && path === "training/bases") {
      return json(route, { bases: BASES, environment: { ready: true, problem: null } });
    }
    if (method === "GET" && path === "datasets") return json(route, { datasets: DATASETS });
    if (method === "GET" && path === "training") {
      counters.trainingList += 1;
      return json(route, { jobs });
    }
    const one = new RegExp(`^training/(${RUN_ID})$`).exec(path);
    if (method === "GET" && one) {
      counters.trainingOneReads += 1;
      const index = jobs.findIndex((entry) => entry.id === one[1]);
      if (index >= 0 && options.finishJobAfterReads !== undefined && counters.trainingOneReads >= options.finishJobAfterReads) {
        jobs[index] = { ...jobs[index], status: "done", stage: "done", step: 200, finishedUtc: "2026-12-14T09:30:00Z" };
      }
      return index >= 0 ? json(route, jobs[index]) : json(route, { error: "Not found." }, 404);
    }
    return json(route, { error: "Not mocked." }, 404);
  });

  return counters;
}

/** Hides or shows the page the way a background tab is: document.hidden changes and visibilitychange fires. */
async function setHidden(page: Page, hidden: boolean) {
  await page.evaluate((value) => {
    Object.defineProperty(document, "hidden", { configurable: true, get: () => value });
    document.dispatchEvent(new Event("visibilitychange"));
  }, hidden);
}

test("a running comparison shows its elapsed time, current task, warm-up and latest output", async ({ page }) => {
  await mockLab(page, {
    comparisons: [comparison({
      elapsedSeconds: 125,
      currentTask: "lru-cache",
      baselineResult: side(12), candidateResult: side(8),
      outputTail: ["starting the baseline backend", "run 1 of 3 finished"],
    })],
  });
  await page.goto("/model-lab");
  await page.getByRole("button", { name: "Compare", exact: true }).click();

  await expect(page.getByText("Elapsed 2 min 5 s")).toBeVisible();
  await expect(page.getByText("Current task: lru-cache")).toBeVisible();
  await expect(page.getByText("Warm-up: baseline 12 s, candidate 8 s")).toBeVisible();
  await expect(page.getByLabel("The latest lines the script wrote")).toContainText("run 1 of 3 finished");
});

test("a running comparison without the new progress fields shows none of them", async ({ page }) => {
  await mockLab(page, { comparisons: [comparison({})] });
  await page.goto("/model-lab");
  await page.getByRole("button", { name: "Compare", exact: true }).click();

  await expect(page.getByRole("status")).toContainText("Running the baseline: 1 of 3 runs done.");
  await expect(page.getByText("Elapsed", { exact: false })).toHaveCount(0);
  await expect(page.getByText("Current task", { exact: false })).toHaveCount(0);
  await expect(page.getByText("Warm-up", { exact: false })).toHaveCount(0);
  await expect(page.getByLabel("The latest lines the script wrote")).toHaveCount(0);
});

test("a failed training run shows its log path, the end of its output and its versions", async ({ page }) => {
  await mockLab(page, {
    jobs: [job({
      status: "failed", stage: "training", error: "The trainer stopped with exit code 1.",
      failureTail: ["step 39 loss 1.2", "CUDA out of memory"], logPath: "C:/lab/logs/my-run.log", versions: { torch: "2.4", peft: "0.12" },
    })],
  });
  await page.goto("/model-lab");
  await page.getByRole("button", { name: "Results", exact: true }).click();

  await expect(page.getByRole("alert").filter({ hasText: "exit code 1" })).toBeVisible();
  await expect(page.getByLabel("The last lines of my-run")).toContainText("CUDA out of memory");
  await expect(page.getByText("Log: C:/lab/logs/my-run.log")).toBeVisible();
  await expect(page.getByText("Versions: torch 2.4, peft 0.12")).toBeVisible();
});

test("a training run without the new fields shows none of them, and a running one shows its elapsed time", async ({ page }) => {
  await mockLab(page, {
    jobs: [job({ elapsedSeconds: 250 })],
  });
  await page.goto("/model-lab");
  await page.getByRole("button", { name: "Results", exact: true }).click();

  await expect(page.getByText("Elapsed 4 min 10 s")).toBeVisible();
  await expect(page.getByText("Versions:", { exact: false })).toHaveCount(0);
  await expect(page.getByText("Log:", { exact: false })).toHaveCount(0);
  await expect(page.getByLabel("The last lines of my-run")).toHaveCount(0);
});

test("a busy lab shows a banner on every tab and holds both Start buttons with the reason", async ({ page }) => {
  await mockLab(page, { status: { busy: true, reason: "A plan is running on worker-a." } });
  await page.goto("/model-lab");

  await expect(page.getByRole("note").filter({ hasText: "The lab is busy: A plan is running on worker-a." })).toBeVisible();

  // The sections stay mounted, so the reason text is looked for inside the open section only.
  await page.getByRole("button", { name: "Compare", exact: true }).click();
  await expect(page.getByRole("note").filter({ hasText: "The lab is busy" })).toBeVisible();
  await expect(page.getByRole("button", { name: "Start comparison", exact: true })).toBeDisabled();
  await expect(page.locator("#ml-section-compare").getByText("A plan is running on worker-a.", { exact: true })).toBeVisible();

  await page.getByRole("button", { name: "Make a model", exact: true }).click();
  await expect(page.getByRole("note").filter({ hasText: "The lab is busy" })).toBeVisible();
  const making = page.locator("#ml-section-make");
  await making.getByRole("button", { name: "Memory map", exact: true }).click();
  await making.getByLabel("Name of your model").fill("my-run");
  await expect(making.getByRole("button", { name: "Start learning" })).toBeDisabled();
  await expect(making.getByRole("button", { name: "Start learning" })).toHaveAccessibleDescription("A plan is running on worker-a.");
});

test("a free lab shows no banner, and an older backend without the status route shows none either", async ({ page }) => {
  await mockLab(page, { status: "missing" });
  await page.goto("/model-lab");
  await expect(page.getByRole("heading", { name: "Model lab" })).toBeVisible();
  await page.locator("#ml-section-make").getByRole("button", { name: "Memory map", exact: true }).click();
  await expect(page.getByRole("button", { name: "Start learning" })).toBeVisible();
  await expect(page.getByText("The lab is busy", { exact: false })).toHaveCount(0);
});

test("a section keeps its form while another tab is open", async ({ page }) => {
  await mockLab(page);
  await page.goto("/model-lab");
  await page.locator("#ml-section-make").getByRole("button", { name: "Memory map", exact: true }).click();
  await page.getByLabel("Name of your model").fill("half-typed");
  await page.getByRole("button", { name: "Answer settings", exact: true }).click();
  await expect(page.getByLabel("Name of your model")).toBeHidden();
  await page.getByRole("button", { name: "Make a model", exact: true }).click();
  await expect(page.getByLabel("Name of your model")).toHaveValue("half-typed");
});

test("a running comparison is read one request at a time, and not while the page is hidden", async ({ page }) => {
  // Each read takes longer than the 2 s poll interval, so a timer that does not wait for the answer would overlap them.
  const counters = await mockLab(page, { comparisons: [comparison({})], comparisonDelayMs: 2500 });
  await page.goto("/model-lab");

  await expect.poll(() => counters.comparisonReads, { timeout: 15000 }).toBeGreaterThanOrEqual(2);
  expect(counters.comparisonMaxInFlight).toBe(1);

  await setHidden(page, true);
  await page.waitForTimeout(1500);
  const whileHidden = counters.comparisonReads;
  await page.waitForTimeout(3000);
  expect(counters.comparisonReads).toBe(whileHidden);

  await setHidden(page, false);
  await expect.poll(() => counters.comparisonReads, { timeout: 15000 }).toBeGreaterThan(whileHidden);
  expect(counters.comparisonMaxInFlight).toBe(1);
});

test("a running training job is read by its own id, and the list is read again when it ends", async ({ page }) => {
  const counters = await mockLab(page, { jobs: [job({})], finishJobAfterReads: 3 });
  await page.goto("/model-lab");
  await page.getByRole("button", { name: "Results", exact: true }).click();

  await expect.poll(() => counters.trainingOneReads, { timeout: 15000 }).toBeGreaterThanOrEqual(2);
  const listWhileRunning = counters.trainingList;
  // The third single read finishes the job; only then is the whole list read again.
  await expect.poll(() => counters.trainingOneReads, { timeout: 15000 }).toBeGreaterThanOrEqual(3);
  await expect.poll(() => counters.trainingList, { timeout: 15000 }).toBe(listWhileRunning + 1);
  await expect(page.locator("li.ml-variant").filter({ hasText: "my-run" })).toContainText("finished");
});
