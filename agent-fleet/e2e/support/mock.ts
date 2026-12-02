import type {
  Page,
  PlaywrightTestArgs,
  PlaywrightTestOptions,
  PlaywrightWorkerArgs,
  PlaywrightWorkerOptions,
  Route,
  TestType,
} from "@playwright/test";
import { baseConfig, contextFixture, ladderPlanId, parkedPlanId, reroutePlanId } from "./fixtures";

/** Answers one route with a JSON body; the status defaults to 200. */
export function json(route: Route, body: unknown, status = 200) {
  return route.fulfill({ status, contentType: "application/json", body: JSON.stringify(body) });
}

/** Routes a URL pattern on the page to one fixed JSON answer. */
export function routeJson(page: Page, pattern: string | RegExp, body: unknown, status = 200) {
  return page.route(pattern, (route) => json(route, body, status));
}

/**
 * Installs the fixture backend for every test in a spec file. Call it once at the top of
 * the file; the routes it sets up are the defaults that a single test can override.
 */
export function useFleetMocks(
  test: TestType<PlaywrightTestArgs & PlaywrightTestOptions, PlaywrightWorkerArgs & PlaywrightWorkerOptions>,
) {
  test.beforeEach(async ({ page }) => {
    let config = JSON.parse(JSON.stringify(baseConfig)) as typeof baseConfig;
    let machineChoice: string | null = null;
    let fitJob: Record<string, unknown> | null = null;
    let fitLatest: Record<string, unknown> | null = null;
    let fitId = 0;

    await page.route("**/api/**", async (route) => {
      const request = route.request();
      const { pathname } = new URL(request.url());
      const reply = (body: unknown, status = 200) => json(route, body, status);

      // Let the local chat runtime advertise its default agent; only
      // fleet/backend APIs are fixture-backed in these browser tests.
      if (pathname.startsWith("/api/copilotkit/")) return route.continue();

      if (pathname === "/api/lab/fit/latest") {
        return fitLatest ? reply(fitLatest) : reply({ reason: "not measured" }, 404);
      }
      if (pathname === "/api/lab/fit" && request.method() === "POST") {
        const body = request.postDataJSON();
        fitId += 1;
        const id = fitId.toString(16).padStart(32, "0");
        const result = { context: 12288, status: "ok", gpuShare: 0.96, tokensPerSecond: 20, loadSeconds: 3, detail: null, completedAtUtc: "2026-10-05T00:00:00Z" };
        const recommendedResult = { ...result, context: 16384, gpuShare: 0.76, tokensPerSecond: 15.2, loadSeconds: 4 };
        const complete = body.node === "hub";
        const measuredModel = config.nodes.find((node) => node.name === body.node)?.model ?? "model-x";
        fitJob = {
          id,
          node: body.node,
          model: measuredModel,
          state: complete ? "complete" : "running",
          currentContext: complete ? null : 16384,
          results: complete ? [result, recommendedResult] : [result],
          recommendation: { context: complete ? 16384 : null, doesNotFullyFit: false, reason: "Keeps enough speed." },
          startedAtUtc: "2026-10-05T00:00:00Z",
          finishedAtUtc: complete ? "2026-10-05T00:01:00Z" : null,
          reason: null,
        };
        if (complete) {
          fitLatest = {
            node: "hub",
            model: measuredModel,
            results: [result, recommendedResult],
            recommendation: { context: 16384, doesNotFullyFit: false, reason: "Keeps enough speed." },
            measuredAtUtc: "2026-10-05T00:00:00Z",
            stale: false,
            staleReason: null,
          };
        }
        return reply({ id }, 202);
      }
      if (pathname === "/api/lab/fit" && request.method() === "GET") return reply(fitJob ? [fitJob] : []);
      if (/^\/api\/lab\/fit\/[0-9a-f]{32}\/cancel$/.test(pathname)) {
        if (fitJob) fitJob = { ...fitJob, state: "cancelled", reason: "Stopped." };
        return reply({});
      }
      if (pathname === "/api/fleet-config/nodes/hub/context" && request.method() === "PATCH") {
        return reply({ reason: "The settings changed since you opened them. Reload and try again.", version: "fixture-version-2" }, 409);
      }

      if (pathname === "/api/fleet-config") {
        if (request.method() === "PUT") {
          const { ifVersion: _ifVersion, ...changes } = request.postDataJSON();
          config = { ...config, ...changes, version: "fixture-version-2" };
        }
        return reply(config);
      }
      if (pathname === "/api/fleet-config/models") {
        return reply({ models: [{ name: "model-new", sizeBytes: 4096 }] });
      }
      if (pathname === "/api/fleet-status") {
        return reply({
          mode: "conservative",
          planMode: false,
          nodes: [{ name: "hub", model: "model-x", ready: true, reachable: true }],
          recentActivity: [],
        });
      }
      if (pathname === "/api/fleet-mode") return reply({ mode: "conservative" });
      if (pathname === "/api/plan-mode") return reply({ enabled: false });
      if (pathname === "/api/live/demo") {
        const after = Number(new URL(request.url()).searchParams.get("after") ?? "0");
        const failed = after > 0;
        return reply({
          plan: {
            id: "demo",
            title: "Collapsible live panels",
            goal: "Keep new failures visible while panels are collapsed.",
            status: "running",
            workingDirectory: "C:/workspace/demo",
            assumptions: [],
            openQuestions: [],
            risks: [],
            diagram: null,
            diagramNote: null,
            updatedUtc: "2026-09-27T00:00:00.000Z",
            events: failed
              ? [{ atUtc: "2026-09-27T00:00:02.000Z", stepId: 1, attempt: 1, kind: "check-failed", tier: "standard", node: "hub", detail: "Expected true; received false" }]
              : [],
            steps: [
              { id: 1, title: "Simulate a new failure", detail: "Wait for the event feed to update.", files: [], verify: "npm test", tier: "standard", status: failed ? "failed" : "running", note: null, attempts: 1 },
            ],
          },
          events: after === 0
            ? [{ id: 1, at: "2026-09-27T00:00:01.000Z", step: 1, kind: "route", node: "hub", text: "model call on hub" }]
            : after === 1
              ? [{ id: 2, at: "2026-09-27T00:00:02.000Z", step: 1, kind: "verification", node: "hub", text: "check failed", ok: false }]
              : [],
          nodes: [{ name: "hub", model: "model-x", ready: true }],
        });
      }
      if (pathname === `/api/live/${reroutePlanId}`) {
        const steps = [{
          id: 1,
          title: "Retry on a selected machine",
          detail: "Keep the requested task tier across all attempts.",
          files: ["src/example.ts"],
          verify: "npm test",
          tier: "light",
          machine: machineChoice,
          parallelGroup: null,
          status: "failed",
          note: "The check failed.",
          attempts: 3,
        }];
        return reply({
          plan: {
            id: reroutePlanId,
            title: "Choose a machine for retry",
            goal: "Reroute a failed step without changing its requested tier.",
            status: "blocked",
            workingDirectory: "C:/workspace/demo",
            assumptions: [],
            openQuestions: [],
            risks: [],
            diagram: null,
            diagramNote: null,
            updatedUtc: "2026-09-27T00:00:00.000Z",
            events: [
              { atUtc: "2026-09-27T00:00:00.000Z", stepId: 1, attempt: 1, kind: "attempt-started", tier: "light", node: "worker-b", detail: "" },
              { atUtc: "2026-09-27T00:00:01.000Z", stepId: 1, attempt: 2, kind: "attempt-started", tier: "heavy", node: "hub", detail: "" },
              { atUtc: "2026-09-27T00:00:02.000Z", stepId: 1, attempt: 3, kind: "attempt-started", tier: "heavy", node: "hub", detail: "" },
              { atUtc: "2026-09-27T00:00:03.000Z", stepId: 1, attempt: 3, kind: "plan-blocked", tier: null, node: null, detail: "The check failed." },
            ],
            steps,
          },
          events: [],
          nodes: [
            { name: "hub", model: "model-x", ready: true, vision: false },
            // As /api/fleet-status sends them: only a worker with a workspace at the step's tier can be chosen for a retry.
            { name: "worker-a", model: "model-y", tier: "light", ready: true, vision: false, workspace: true },
            { name: "worker-b", model: "model-y", tier: "light", ready: true, vision: false, workspace: true },
            { name: "vision", model: "model-vision", ready: true, vision: true },
          ],
        });
      }
      if (pathname === `/api/live/${ladderPlanId}`) {
        const at = (second: number) => `2026-09-27T00:00:${String(second).padStart(2, "0")}.000Z`;
        return reply({
          plan: {
            id: ladderPlanId,
            title: "Repair ladder",
            goal: "Show where a step is on the repair ladder.",
            status: "running",
            workingDirectory: "C:/workspace/demo",
            assumptions: [],
            openQuestions: [],
            risks: [],
            diagram: null,
            diagramNote: null,
            updatedUtc: at(10),
            events: [
              { atUtc: at(0), stepId: 1, attempt: 1, kind: "attempt-started", tier: "standard", node: "worker-a", modelNode: "worker-a", rung: 1, round: 1, detail: "" },
              { atUtc: at(1), stepId: 1, attempt: 1, kind: "round-classified", tier: "standard", node: "worker-a", modelNode: "worker-a", failureClass: "NoOp", filesChanged: 0, rung: 1, round: 1, detail: "Round classified: NoOp." },
              { atUtc: at(2), stepId: 1, attempt: 1, kind: "check-failed", tier: "standard", node: "worker-a", rung: 1, round: 1, detail: "FAILED widget::renders" },
              { atUtc: at(3), stepId: 1, attempt: 1, kind: "rung-changed", tier: "standard", node: "hub", modelNode: "hub", rung: 2, detail: "Climbing from rung 1 (the requested tier) to rung 2 (the hub model, same conversation) on hub: the last round made no edit and changed no file." },
              { atUtc: at(4), stepId: 1, attempt: 1, kind: "attempt-started", tier: "standard", node: "hub", modelNode: "hub", rung: 2, round: 1, detail: "Round 1: the output of the failed check goes back into the same conversation." },
              { atUtc: at(5), stepId: 1, attempt: 1, kind: "round-classified", tier: "standard", node: "hub", modelNode: "hub", failureClass: "CodeProgress", filesChanged: 1, changedFiles: ["src/widget.ts"], rung: 2, round: 1, detail: "Round classified: CodeProgress." },
              { atUtc: at(5), stepId: 1, attempt: 1, kind: "round-rolled-back", tier: "standard", node: "hub", modelNode: "hub", failureClass: "RolledBack", rung: 2, round: 1, changedFiles: ["src/widget.ts"], detail: "Round 1 (rung 2) left 9 failing where round 2 had 6 failing, so it was undone: src/widget.ts, as they were after round 2." },
              { atUtc: at(6), stepId: 1, attempt: 1, kind: "attempt-started", tier: "standard", node: "hub", modelNode: "hub", rung: 2, round: 2, detail: "Round 2: the output of the failed check goes back into the same conversation." },
              { atUtc: at(7), stepId: 1, attempt: 1, kind: "check-healed", tier: "standard", node: "hub", rung: 2, round: 2, checkBefore: "npm run build && npm test", checkAfter: "npm run build; if ($?) { npm test }", detail: "The check was changed because the shell cannot parse the check: PowerShell 5.1 has no && (Same programs and arguments, written so the shell accepts them.)" },
              { atUtc: at(8), stepId: 1, attempt: 1, kind: "environment-repaired", tier: "standard", node: "worker-a", failureClass: "Repaired", failureSignature: "node-modules", rung: 2, round: 2, detail: "Install the project's declared dependencies. `npm ci` succeeded: added 120 packages" },
            ],
            steps: [
              { id: 1, title: "Fix the failing tests", detail: "Make the widget tests pass.", files: ["src/widget.ts"], verify: "npm run build; if ($?) { npm test }", originalVerify: "npm run build && npm test", tier: "standard", machine: "worker-a", status: "running", note: null, attempts: 1 },
            ],
          },
          events: [],
          nodes: [
            { name: "hub", model: "model-x", ready: true, vision: false },
            { name: "worker-a", model: "model-y", tier: "standard", ready: true, vision: false, workspace: true },
          ],
        });
      }
      if (pathname === `/api/live/${parkedPlanId}`) {
        const at = (second: number) => `2026-09-27T00:01:${String(second).padStart(2, "0")}.000Z`;
        const step = (id: number, title: string, status: string, dependsOn: number[], note: string | null = null) => ({
          id, title, detail: "", files: [], verify: "npm test", tier: "standard", machine: "worker-a", status, note, attempts: status === "pending" ? 0 : 3, dependsOn,
        });
        return reply({
          plan: {
            id: parkedPlanId,
            title: "Two features",
            goal: "One step gets stuck; the independent one goes on.",
            status: "running",
            workingDirectory: "C:/workspace/demo",
            assumptions: [],
            openQuestions: [],
            risks: [],
            diagram: null,
            diagramNote: null,
            updatedUtc: at(30),
            events: [
              { atUtc: at(0), stepId: 2, attempt: 3, kind: "attempt-started", tier: "standard", node: "worker-a", modelNode: "worker-a", rung: 3, round: 3, detail: "" },
              { atUtc: at(10), stepId: 2, attempt: 3, kind: "step-parked", tier: "standard", node: null, failureClass: "Parked", failureSignature: "check-kept-failing", detail: "Step 2 (Feature A) did not pass its check after 6 rounds over 3 attempts: every rung of the repair ladder had its rounds." },
              { atUtc: at(20), stepId: 3, attempt: 1, kind: "attempt-started", tier: "standard", node: "worker-a", modelNode: "worker-a", rung: 1, round: 1, detail: "" },
            ],
            steps: [
              step(1, "Base", "done", []),
              step(2, "Feature A", "parked", [1], "Did not pass its check after 6 rounds over 3 attempts."),
              step(3, "Feature B", "running", [1]),
              step(4, "Integration", "pending", [1, 2, 3]),
            ],
          },
          events: [],
          nodes: [
            { name: "hub", model: "model-x", ready: true, vision: false },
            { name: "worker-a", model: "model-y", tier: "standard", ready: true, vision: false, workspace: true },
          ],
        });
      }
      if (pathname === `/api/plans/${parkedPlanId}/retry` && request.method() === "POST") {
        return reply({ id: parkedPlanId });
      }
      if (pathname === `/api/plans/${reroutePlanId}/machine` && request.method() === "POST") {
        machineChoice = request.postDataJSON().machine ?? null;
        return reply({ machine: machineChoice });
      }
      if (pathname === "/api/setup") {
        return reply({
          ready: true,
          firstRun: false,
          checks: [],
          suggestions: [],
          hub: { hostname: "localhost", addresses: ["127.0.0.1"] },
          hardware: { ramGb: 64, gpu: null, vramGb: 0, freeDiskGb: null },
        });
      }
      if (pathname === "/api/setup/ollama-versions") return reply({ latest: null, machines: [] });
      if (pathname === "/api/setup/ollama-updates") return reply([]);
      if (pathname === "/api/feedback" || pathname === "/api/plans" || pathname === "/api/sessions" || pathname === "/api/live/sessions") {
        return reply([]);
      }
      if (/^\/api\/contexts\/[^/]+\/deliveries$/.test(pathname)) {
        return reply([
          {
            id: 1,
            node: "worker1",
            atUtc: "2026-09-27T00:03:00.000Z",
            payload: {
              text: "Error and partial response were provided to this agent.",
              eventIds: [1, 2],
              taskId: "task-2",
            },
          },
        ]);
      }
      if (/^\/api\/contexts\/[^/]+$/.test(pathname)) return reply(contextFixture);
      return reply({});
    });
  });
}
