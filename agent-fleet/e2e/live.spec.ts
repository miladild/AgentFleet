import { expect, test } from "@playwright/test";
import { ladderPlanId, parkedPlanId, reroutePlanId } from "./support/fixtures";
import { routeJson, useFleetMocks } from "./support/mock";

useFleetMocks(test);

test("notifies when a step parks while its plan keeps running", async ({ page }) => {
  await routeJson(page, "**/api/plans", [{
    id: parkedPlanId,
    title: "Two features",
    status: "running",
    stepsDone: 1,
    stepsTotal: 4,
    updatedUtc: "2026-10-06T00:00:00.000Z",
    parkedSteps: [{ stepId: 2, title: "Feature A", parkedAtUtc: "2026-10-06T00:00:00.000Z", cause: "check-kept-failing" }],
  }]);

  await page.goto("/");
  await page.getByRole("button", { name: "Notifications, 1 new" }).click();

  const notice = page.getByRole("complementary", { name: "Recent plan results" });
  await expect(notice).toContainText("Step parked");
  await expect(notice).toContainText("Step 2 (Feature A) needs attention · check-kept-failing. The plan continues.");
  await expect(notice.getByRole("button", { name: "Open plan" })).toBeVisible();
});

test("keeps new errors visible while the Live view panels are collapsed", async ({ page }) => {
  await page.goto("/live/demo");

  const pipeline = page.locator(".live-tile.focus");
  const rail = page.locator(".live-rail");
  const railSummary = rail.locator(":scope > summary");
  const journal = page.locator(".live-logtile");
  const journalSummary = journal.locator(":scope > summary");

  await expect(pipeline).toBeVisible();
  await expect(railSummary).toContainText("1 busy");
  const pipelineWidth = (await pipeline.boundingBox())?.width ?? 0;
  await railSummary.click();
  await expect(rail).toHaveJSProperty("open", false);
  await expect.poll(async () => (await pipeline.boundingBox())?.width ?? 0).toBeGreaterThan(pipelineWidth);

  await expect(journalSummary).toContainText("0 alerts");
  await journalSummary.click();
  await expect(journal).toHaveJSProperty("open", false);

  // The next feed update adds a failed check while both panels are closed.
  await expect(railSummary).toContainText("1 failed", { timeout: 5000 });
  await expect(journalSummary).toContainText("2 alerts", { timeout: 5000 });
  await expect(pipeline).toBeVisible();

  await journalSummary.click();
  await expect(rail).toHaveJSProperty("open", false);
  await expect(journal.getByText("check failed", { exact: true })).toBeVisible();
  await railSummary.click();
  await expect(journal).toHaveJSProperty("open", true);
});

test("keeps open Live panels inside their bounds at zoomed desktop width", async ({ page }) => {
  await page.setViewportSize({ width: 1000, height: 791 });
  await page.goto(`/live/${reroutePlanId}`);

  const rail = page.locator(".live-rail");
  const side = page.locator(".live-side");
  const inspector = page.locator(".live-inspector");
  const journal = page.locator(".live-logtile");
  const logBody = page.locator(".live-log-body");
  const log = page.locator(".live-log");
  const [railBox, sideBox, inspectorBox, journalBox, logBodyBox, logBox] = await Promise.all([
    rail.boundingBox(),
    side.boundingBox(),
    inspector.boundingBox(),
    journal.boundingBox(),
    logBody.boundingBox(),
    log.boundingBox(),
  ]);

  expect(railBox && sideBox && inspectorBox && journalBox && logBodyBox && logBox).toBeTruthy();
  expect(sideBox!.y + sideBox!.height).toBeLessThanOrEqual(railBox!.y + railBox!.height + 1);
  expect(inspectorBox!.y + inspectorBox!.height).toBeLessThanOrEqual(journalBox!.y + 1);
  expect(logBodyBox!.height).toBeGreaterThan(120);
  expect(logBox!.height).toBeGreaterThan(100);
});

test("reroutes a failed step without changing its requested tier", async ({ page }) => {
  await page.goto(`/live/${reroutePlanId}`);
  await page.getByRole("button", { name: /#1 Retry on a selected machine/ }).click();

  const machine = page.getByRole("combobox", { name: "Machine for step #1" });
  await expect(machine).toHaveValue("");
  expect((await machine.locator("option").allTextContents()).join("\n")).not.toContain("model-vision");
  await expect(page.locator(".live-node.failed .tier")).toHaveText("light");
  await expect(page.locator(".live-inspector .tier")).toHaveText("light");
  await expect(page.locator(".live-inspector .tier")).not.toHaveClass(/raised/);

  const routeRequest = page.waitForRequest((request) => request.url().endsWith(`/api/plans/${reroutePlanId}/machine`) && request.method() === "POST");
  await machine.selectOption("worker-a");
  const request = await routeRequest;
  expect(request.postDataJSON()).toEqual({ stepId: 1, machine: "worker-a" });
  await expect(machine).toHaveValue("worker-a");
  await expect(page.locator(".live-inspector")).toContainText("task stays light");
});

test("shows where a step is on the repair ladder and says each climb in plain words", async ({ page }) => {
  await page.goto(`/live/${ladderPlanId}`);

  await expect(page.locator(".live-node .tries")).toContainText("rung 2 · round 2");
  await page.getByRole("button", { name: /Fix the failing tests/ }).click();
  await expect(page.locator(".live-inspector")).toContainText("rung 2 (hub model, same conversation), round 2");

  const log = page.locator(".live-log");
  await expect(log).toContainText("round 1 (rung 1): nothing changed · changed no file");
  await expect(log).toContainText("round 1 (rung 2): failed, but the failures changed · changed src/widget.ts");
  await expect(log).toContainText("Climbing from rung 1 (the requested tier) to rung 2 (the hub model, same conversation) on hub");
  await expect(log).toContainText("so it was undone: src/widget.ts, as they were after round 2");

  // A check the fleet changed says what it was and what it is, and a repair of the machine is a line of its own.
  await expect(log).toContainText("the check was changed: npm run build && npm test → npm run build; if ($?) { npm test }");
  await expect(log).toContainText("`npm ci` succeeded: added 120 packages");
});

test("shows a parked step, what waits for it and what goes on, and retries just that step", async ({ page }) => {
  await page.goto(`/live/${parkedPlanId}`);

  // The plan is still running: the parked step is set aside, the independent one is working, the last waits.
  await expect(page.locator(".live-status")).toContainText("running");
  await expect(page.locator(".live-node.parked")).toHaveCount(1);
  await expect(page.locator(".live-node.parked")).toContainText("Feature A");
  await expect(page.locator(".live-node.running")).toContainText("Feature B");
  const waiting = page.locator(".live-node.pending.held");
  await expect(waiting).toHaveCount(1);
  await expect(waiting).toContainText("waiting on #2");
  await expect(page.locator(".parked-count")).toContainText("1");

  // Features A and B stand side by side: independent steps share a stage, and nothing says they run "with" each other.
  await expect(page.locator(".live-node .with")).toHaveCount(0);
  await expect(page.locator(".live-bar .live-ws i")).toHaveCount(3);
  await expect(page.locator(".live-bar .live-ws i.parked")).toHaveCount(1);

  const banner = page.locator(".live-banner.parked-list");
  await expect(banner).toContainText("PARKED");
  await expect(banner).toContainText("the rest of the plan goes on");
  await expect(banner).toContainText("waiting on it: #4");
  await expect(banner).toContainText("#2 Feature A");

  const retryRequest = page.waitForRequest((request) => request.url().includes(`/api/plans/${parkedPlanId}/retry`) && request.method() === "POST");
  await banner.getByRole("button", { name: /retry step 2/ }).click();
  expect(new URL((await retryRequest).url()).searchParams.get("step")).toBe("2");
});

test("shows an error and its successful cross-agent handoff in Context", async ({ page }) => {
  await page.goto("/");
  await page.getByRole("button", { name: "Context", exact: true }).click();

  await expect(page.getByRole("heading", { name: "Latest handoff" })).toBeVisible();
  await expect(page.getByText(/stream: Model disconnected/)).toBeVisible();
  await expect(page.getByText(/verification.*passed npm test/i)).toBeVisible();
  await expect(page.getByText("Next: Retry with fallback using the recorded partial output.")).toBeVisible();

  await expect(page.getByRole("heading", { name: "What agents actually received" })).toBeVisible();
  await page.getByText(/worker1 - 2 events/).click();
  await expect(page.getByText("Error and partial response were provided to this agent.")).toBeVisible();
});

test("the plan run log labels missing loop-guard history and shows recorded counts", async ({ page }) => {
  const planId = "dddddddddddddddddddddddddddddddd";
  const now = "2026-10-05T00:00:00Z";
  const plan = {
    id: planId,
    title: "Loop guard recording",
    goal: "Show round notes in the run log.",
    status: "running",
    workingDirectory: null,
    assumptions: [],
    openQuestions: [],
    risks: [],
    diagram: null,
    diagramNote: null,
    steps: [{ id: 1, title: "Record round history", detail: "", files: [], verify: null, tier: "standard", status: "running", note: null, attempts: 1 }],
    updatedUtc: now,
    events: [
      { atUtc: now, stepId: 1, attempt: 1, kind: "round-classified", tier: "standard", node: "worker-a", detail: "Old event", loopGuardNotes: null },
      { atUtc: now, stepId: 1, attempt: 1, kind: "round-classified", tier: "standard", node: "worker-a", detail: "New event", loopGuardNotes: 2 },
    ],
  };
  await routeJson(page, "**/api/plans", [{ ...plan, stepsDone: 0, stepsTotal: 1 }]);
  await routeJson(page, "**/api/plans/*", plan);

  await page.goto("/");
  await page.getByRole("button", { name: /^Plans/ }).click();
  await page.getByRole("button", { name: /Loop guard recording/ }).click();
  await page.getByText("Run log (2 events)").click();
  const runLog = page.getByText("Run log (2 events)").locator("xpath=ancestor::details");
  await expect(runLog).toContainText("loop guard notes: not recorded");
  await expect(runLog).toContainText("loop guard notes: 2");
});
