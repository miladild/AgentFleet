import { expect, test, type Page, type Route } from "@playwright/test";
import { mkdirSync } from "node:fs";
import { join } from "node:path";
import { json, useFleetMocks } from "./support/mock";

useFleetMocks(test);

const DATASET_ID = "d".repeat(32);
const NEW_DATASET_ID = "e".repeat(32);
const RUN_ID = "2".repeat(32);

const size = (weightsB: number, width: number, loraWidths: number, tokensPerSecond: number) => ({ weightsB, layers: 32, width, loraWidths, contextBytesPerToken: 32768, tokensPerSecond });
const BASES = [
  { id: "owner/Small-4B", stockModel: "small:4b", note: "Quick to teach. A good first choice.", size: size(4, 2560, 55808, 2400) },
  { id: "owner/Middle-9B", stockModel: "middle:9b", note: "More capable, slower to teach.", size: size(9, 4096, 75776, 1200) },
];
const HARDWARE = { cardName: "Test card", cardGb: 16, ramGb: 64, freeDiskGb: 400 };
/** 120 examples, three of them longer than 2,048 tokens. */
const LENGTHS = [...Array<number>(117).fill(300), 3000, 3000, 5000];

type Check = { id: string; ok: boolean; text: string; fix: string | null };
type Options = {
  engine?: "ready" | "missing";
  /** The ready checks that fail; "missing" leaves the route out, as an older backend does. */
  failing?: Check[] | "missing";
  refuse?: string;
};

/** Answers the routes that making a model uses, from memory. */
async function mockLab(page: Page, options: Options = {}) {
  const datasets = [{ id: DATASET_ID, name: "Support replies", examples: 120, createdUtc: "2026-12-01T10:00:00Z" }];
  const jobs: Record<string, unknown>[] = [];
  const starts: Record<string, unknown>[] = [];
  const asked: Record<string, unknown>[] = [];
  const state = { failing: options.failing, engine: options.engine ?? "ready" };

  await page.route("**/api/model-lab/**", async (route: Route) => {
    const request = route.request();
    const path = new URL(request.url()).pathname.replace("/api/model-lab/", "");
    const call = `${request.method()} ${path}`;
    switch (call) {
      case "GET training/bases": {
        const ready = state.engine === "ready";
        return json(route, {
          bases: BASES,
          hardware: HARDWARE,
          environment: {
            ready,
            problem: ready ? null : "The training environment is missing.",
            runtime: { state: state.engine, unslothVersion: ready ? "2026.12.9" : null, unslothZooVersion: null, llamaCppTag: null, previousVersion: ready ? "2026.11.2" : null },
          },
        });
      }
      case "GET datasets":
        return json(route, { datasets });
      case `GET datasets/${DATASET_ID}/lengths`:
        return json(route, { approximate: true, lengths: LENGTHS });
      case "GET training":
        return json(route, { jobs });
      case "GET training/runtime/update":
        return json(route, { update: null });
      case "GET machines":
        return json(route, { machines: [] });
      case "GET status":
        return json(route, { busy: false, reason: null });
      case "POST training/ready": {
        asked.push(request.postDataJSON());
        if (state.failing === "missing") return route.fulfill({ status: 404 });
        const failing = state.failing ?? [];
        const checks: Check[] = [
          { id: "engine", ok: true, text: "The training engine is ready.", fix: null },
          { id: "name", ok: true, text: "The name is free.", fix: null },
          { id: "ollama", ok: true, text: "Ollama is running and has the matching model.", fix: null },
          { id: "card", ok: true, text: "The graphics card can be freed.", fix: null },
          { id: "disk", ok: true, text: "There is enough room on the disk.", fix: null },
        ].map((check) => failing.find((entry) => entry.id === check.id) ?? check);
        return json(route, { ready: failing.length === 0, checks });
      }
      case "POST training": {
        const body = request.postDataJSON() as Record<string, unknown>;
        starts.push(body);
        if (options.refuse) return json(route, { error: options.refuse }, 409);
        const job = {
          id: RUN_ID, name: body.name, baseModel: body.baseModel, stockModel: body.stockModel, datasetId: body.datasetId, status: "running",
          stage: "training", step: 4, totalSteps: 45, loss: 1.2, error: null, createdUtc: "2026-12-14T09:00:00Z", finishedUtc: null, models: [],
        };
        jobs.unshift(job);
        return json(route, job, 202);
      }
      case `GET training/${RUN_ID}`:
        return json(route, jobs[0]);
    }
    return json(route, { error: "Not mocked." }, 404);
  });
  return { starts, asked, datasets, state };
}

const make = (page: Page) => page.locator("#ml-section-make");
const startButton = (page: Page) => make(page).getByRole("button", { name: "Start learning" });

async function openWorkbench(page: Page) {
  await page.goto("/model-lab");
  await make(page).getByRole("button", { name: "Workbench", exact: true }).click();
  await expect(make(page).getByRole("heading", { name: "Your recipe" })).toBeVisible();
}

test("a first visit opens the guided view, and the chosen view is kept", async ({ page }) => {
  const errors: string[] = [];
  page.on("console", (message) => {
    if (message.type() === "error" && /hydrat/i.test(message.text())) errors.push(message.text());
  });
  await mockLab(page);
  await page.goto("/model-lab");
  await expect(page.getByRole("button", { name: "Make a model", exact: true })).toHaveAttribute("aria-current", "page");
  await expect(make(page).getByRole("button", { name: "Guided", exact: true })).toHaveAttribute("aria-pressed", "true");

  await make(page).getByRole("button", { name: "Workbench", exact: true }).click();
  await page.reload();
  await expect(make(page).getByRole("button", { name: "Workbench", exact: true })).toHaveAttribute("aria-pressed", "true");
  await expect(make(page).getByRole("heading", { name: "Your recipe" })).toBeVisible();
  expect(errors).toEqual([]);
});

test("a model is made from the workbench: recipe, checks, start, and on to the run", async ({ page }) => {
  const lab = await mockLab(page);
  await openWorkbench(page);
  const recipe = make(page).getByRole("region", { name: "Your recipe" });

  // Without a name Start is off, and says why.
  await expect(startButton(page)).toBeDisabled();

  await recipe.getByRole("button", { name: /the goal/ }).click();
  await recipe.getByRole("radio", { name: /Get good at one small job/ }).check();
  await expect(recipe.getByRole("button", { name: /get good at one small job \(the goal\)/ })).toBeVisible();

  await recipe.getByRole("button", { name: /times through the examples/ }).click();
  const slider = recipe.getByRole("slider", { name: "Times through the examples" });
  await slider.fill("5");
  await expect(recipe.getByRole("button", { name: /^5 times/ })).toBeVisible();

  await recipe.getByRole("button", { name: /the name of your model/ }).click();
  await recipe.getByLabel("Name of your model").fill("commit-writer");
  await recipe.getByRole("button", { name: "Done" }).click();
  await expect(recipe.getByRole("button", { name: /^commit-writer/ })).toBeFocused();

  await expect(make(page).getByRole("list", { name: "Ready checks" }).getByRole("listitem")).toHaveCount(5);
  await expect(startButton(page)).toBeEnabled();
  expect(lab.starts).toEqual([]);
  await startButton(page).click();

  // The page goes on to the run.
  await expect(page.getByRole("button", { name: "Results", exact: true })).toHaveAttribute("aria-current", "page");
  await expect(page.locator("#ml-section-results")).toContainText("commit-writer");
  expect(lab.starts).toHaveLength(1);
  expect(lab.starts[0]).toMatchObject({
    baseModel: "owner/Small-4B", stockModel: "small:4b", datasetId: DATASET_ID, name: "commit-writer", epochs: 5, maxSeqLength: 2048, includeBaseline: true,
  });

  // While it runs, the recipe is for the next one: it has a free name and Start waits.
  await page.getByRole("button", { name: "Make a model", exact: true }).click();
  await expect(make(page).getByText("A model is being made.")).toBeVisible();
  await expect(startButton(page)).toBeDisabled();
  await expect(recipe.getByRole("button", { name: /the name of your model/ })).not.toHaveText(/^commit-writer \(/);
});

test("the change panel explains a setting, says what a change does, and takes it back", async ({ page }) => {
  await mockLab(page);
  await openWorkbench(page);
  const recipe = make(page).getByRole("region", { name: "Your recipe" });
  const panel = make(page).getByRole("complementary", { name: "What this changes" });

  await recipe.getByRole("button", { name: /the longest example/ }).click();
  await expect(panel.getByRole("heading", { name: "Longest example", exact: true })).toBeVisible();
  await expect(panel).toContainText("Longer examples take part. It needs more graphics memory.");
  await expect(recipe.getByText("3 of 120 examples are longer than 2,048 tokens and are left out.").first()).toBeVisible();

  await recipe.getByRole("slider", { name: "Longest example" }).fill("5");
  await expect(panel).toContainText("2,048 tokens");
  await expect(panel).toContainText("8,192 tokens");
  await expect(panel.getByText(/^More than before/).first()).toBeVisible();
  await expect(panel).toContainText("Less than before (3)");

  await panel.getByRole("button", { name: "Undo this change" }).click();
  await expect(recipe.getByRole("button", { name: /^2,048 tokens/ })).toBeVisible();
  await expect(panel.getByRole("button", { name: "Undo this change" })).toHaveCount(0);
});

test("text that is not a number changes nothing, and says so", async ({ page }) => {
  await mockLab(page);
  await openWorkbench(page);
  const recipe = make(page).getByRole("region", { name: "Your recipe" });
  await recipe.getByRole("button", { name: /the longest example/ }).click();
  await recipe.getByText("Type an exact value").click();
  const box = recipe.getByRole("textbox", { name: "Longest example, exact number of tokens" });
  await box.fill("1500");
  await expect(recipe.getByRole("button", { name: /^1,500 tokens/ })).toBeVisible();
  await box.fill("lots");
  await expect(recipe.getByText("That is not a number. 1,500 is still used.")).toBeVisible();
  await box.blur();
  await expect(box).toHaveValue("1500");
});

test("a model that will not fit offers changes that make room", async ({ page }) => {
  await mockLab(page);
  await openWorkbench(page);
  const recipe = make(page).getByRole("region", { name: "Your recipe" });
  await recipe.getByRole("button", { name: /the starting model/ }).click();
  await recipe.getByRole("radio", { name: /Middle-9B/ }).check();
  await recipe.getByRole("button", { name: /the longest example/ }).click();
  await recipe.getByRole("slider", { name: "Longest example" }).fill("5");
  await expect(make(page).getByText("This will probably not fit on the graphics card", { exact: false })).toBeVisible();
  await make(page).getByRole("button", { name: /^Shorten the longest example/ }).click();
  await expect(make(page).getByText("This will probably not fit on the graphics card", { exact: false })).toHaveCount(0);
});

test("a model is made with the guided path, one question at a time", async ({ page }) => {
  const lab = await mockLab(page);
  await page.goto("/model-lab");
  const next = make(page).getByRole("button", { name: "Next", exact: true });
  await expect(next).toBeDisabled();
  await make(page).getByRole("radio", { name: /Get good at one small job/ }).check();
  await next.click();
  await expect(make(page).getByRole("radio", { name: /Small 4B/ })).toBeChecked();
  await next.click();
  await expect(make(page).getByRole("radio", { name: /Support replies/ })).toBeChecked();
  await next.click();
  await make(page).getByRole("radio", { name: /Gentle/ }).check();
  await next.click();
  await expect(make(page).getByLabel("Name of your model")).toHaveValue("one-job");
  await startButton(page).click();
  await expect(page.getByRole("heading", { name: "Runs and results" })).toBeVisible();
  await expect(page.locator("#ml-section-results")).toContainText("Step 4 of 45");
  expect(lab.starts).toHaveLength(1);
  expect(lab.starts[0]).toMatchObject({ name: "one-job", baseModel: "owner/Small-4B", epochs: 2, loraRank: 8, compression: "q4_k_m" });
});

test("a failed check holds Start back with its fix, and can be asked again", async ({ page }) => {
  const lab = await mockLab(page, { failing: [{ id: "disk", ok: false, text: "The disk has 12 GB free and this needs about 25 GB.", fix: "Free some space, or pick a smaller model." }] });
  await openWorkbench(page);
  await make(page).getByRole("button", { name: /the name of your model/ }).click();
  await make(page).getByLabel("Name of your model").fill("first-try");
  const checks = make(page).getByRole("list", { name: "Ready checks" });
  await expect(checks).toContainText("Needs attention: The disk has 12 GB free");
  await expect(checks).toContainText("Free some space, or pick a smaller model.");
  await expect(startButton(page)).toBeDisabled();
  await expect(startButton(page)).toHaveAccessibleDescription("The disk has 12 GB free and this needs about 25 GB.");

  lab.state.failing = [];
  await make(page).getByRole("button", { name: "Check again" }).click();
  await expect(startButton(page)).toBeEnabled();
});

test("a backend without the ready checks lets the start decide, and a refusal is shown", async ({ page }) => {
  await mockLab(page, { failing: "missing", refuse: "A plan is running on worker-a." });
  await openWorkbench(page);
  await make(page).getByRole("button", { name: /the name of your model/ }).click();
  await make(page).getByLabel("Name of your model").fill("first-try");
  await expect(startButton(page)).toBeEnabled();
  await expect(make(page).getByRole("list", { name: "Ready checks" })).toHaveCount(0);
  await startButton(page).click();
  await expect(make(page).getByRole("alert")).toContainText("A plan is running on worker-a.");
});

test("examples made on the way are picked when the person comes back", async ({ page }) => {
  const lab = await mockLab(page);
  await openWorkbench(page);
  await make(page).getByRole("button", { name: /your examples/ }).click();
  await make(page).getByRole("button", { name: "Add examples" }).click();
  await expect(page.getByRole("heading", { name: "Build a dataset" })).toBeVisible();
  lab.datasets.unshift({ id: NEW_DATASET_ID, name: "Ticket labels", examples: 80, createdUtc: "2026-12-14T10:00:00Z" });
  await page.getByRole("button", { name: "Back to your model" }).click();
  await expect(make(page).getByRole("button", { name: /^80 examples/ })).toBeVisible();
});

test("the engine is one line when it works, and in front when it is missing", async ({ page }) => {
  const lab = await mockLab(page);
  await page.goto("/model-lab");
  const line = make(page).getByRole("button", { name: "Training engine ready" });
  await expect(line).toHaveAttribute("aria-expanded", "false");
  await line.click();
  await expect(make(page).getByRole("button", { name: "Check for updates" })).toBeVisible();
  await expect(make(page).getByRole("button", { name: "Roll back to 2026.11.2" })).toBeVisible();

  lab.state.engine = "missing";
  await page.reload();
  await expect(make(page).getByRole("alert")).toContainText("The training environment is missing.");
  await expect(make(page).getByRole("alert")).toContainText("Run scripts/model-lab/setup.sh in WSL");
});

for (const width of [1440, 390]) {
  for (const theme of ["dark", "light"] as const) {
    test(`making a model at ${width}px in ${theme} theme`, async ({ page }) => {
      await mockLab(page, { failing: [{ id: "disk", ok: false, text: "The disk has 12 GB free and this needs about 25 GB.", fix: "Free some space, or pick a smaller model." }] });
      await page.addInitScript((choice) => localStorage.setItem("agent-fleet.theme.v1", choice), theme);
      await page.setViewportSize({ width, height: 900 });
      await openWorkbench(page);
      await expect(page.locator("html")).toHaveAttribute("data-theme", theme);
      const shots = join(process.cwd(), "test-results", "model-lab");
      mkdirSync(shots, { recursive: true });
      const overflow = () => page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
      /** The page scrolls inside itself, so the window is made as tall as the page for the picture. */
      const shoot = async (name: string) => {
        const height = await page.locator(".ml-page").evaluate((element) => element.scrollHeight);
        await page.setViewportSize({ width, height: Math.max(900, height) });
        await page.screenshot({ path: join(shots, `make-${name}-${width}-${theme}.png`) });
        await page.setViewportSize({ width, height: 900 });
        expect(await overflow()).toBeLessThanOrEqual(0);
      };

      await make(page).getByRole("button", { name: /the name of your model/ }).click();
      await make(page).getByLabel("Name of your model").fill("support-tone");
      await make(page).getByRole("button", { name: /the starting model/ }).click();
      await make(page).getByRole("radio", { name: /Middle-9B/ }).check();
      await shoot("model");
      await make(page).getByRole("button", { name: /the longest example/ }).click();
      await make(page).getByRole("slider", { name: "Longest example" }).fill("4");
      await expect(make(page).getByRole("list", { name: "Ready checks" })).toBeVisible();
      await shoot("length");
      await make(page).getByRole("button", { name: "Settings for experts" }).click();
      await shoot("experts");
      await make(page).getByRole("button", { name: "Memory map", exact: true }).click();
      await make(page).getByRole("button", { name: /Working space|working/i }).first().click();
      await shoot("map");
      await make(page).getByRole("button", { name: "When it answers" }).click();
      await shoot("map-answers");

      await make(page).getByRole("button", { name: "Guided", exact: true }).click();
      for (const step of ["goal", "model", "examples", "hard", "check"]) {
        await shoot(`guided-${step}`);
        if (step !== "check") await make(page).getByRole("button", { name: "Next", exact: true }).click();
      }
    });
  }
}
