// Run with: npm test (compiles first). Each backend call the extension makes without a signal of its own ends after a
// timeout: 15 seconds for a quick call, 60 seconds for a plan report and for approve, reject and stop. The server here
// never answers, and the clock is mocked, so no test waits in real time.
const test = require("node:test");
const assert = require("node:assert/strict");
const harness = require("./support/vscodeHarness.js");

const { state, BACKEND } = harness;
const { loadFleetMcpTools } = require("../out/mcpTools.js");
const { loadTranscript, saveSession } = require("../out/sessions.js");
const { planAction, planReport, showPlanStatus } = require("../out/planApi.js");
const { followPlan } = require("../out/planWatch.js");
const { registerChatContinuation } = require("../out/chatContinuation.js");
const { RunPlanTool } = require("../out/extension.js");

const QUICK = 15000;
const LONG = 60000;
const PLAN_ID = "0123456789abcdef0123456789abcdef";
const CONTEXT_ID = "11111111-2222-3333-4444-555555555555";

harness.installHarness();
test.beforeEach(() => test.mock.timers.enable({ apis: ["setTimeout"] }));
test.afterEach(() => test.mock.timers.reset());

const flush = () => new Promise((resolve) => setImmediate(resolve));

// Records each request. A reply from `answer(url, init)` comes at once; with no reply the request never answers, and
// it ends only when the caller's signal aborts, the way a real request does.
function serve(answer = () => undefined) {
  const calls = [];
  globalThis.fetch = (input, init = {}) => {
    const url = typeof input === "string" ? input : input.url;
    calls.push({ url, method: String(init.method || "GET").toUpperCase(), signal: init.signal });
    const reply = answer(url, init);
    if (reply) return Promise.resolve(reply);
    return new Promise((_, reject) => {
      init.signal?.addEventListener("abort", () => reject(init.signal.reason), { once: true });
    });
  };
  return calls;
}

function jsonReply(body) {
  return new Response(JSON.stringify(body), { status: 200, headers: { "content-type": "application/json" } });
}

// Waits until `ms` have passed on the mocked clock. The call must still be waiting one millisecond before, and must have
// ended at `ms`. Returns how it ended: { value } or { error }.
async function endsAt(ms, promise) {
  let outcome;
  promise.then(
    (value) => {
      outcome = { value };
    },
    (error) => {
      outcome = { error };
    },
  );
  await flush();
  test.mock.timers.tick(ms - 1);
  await flush();
  assert.equal(outcome, undefined, `still waiting one millisecond before ${ms} ms`);
  test.mock.timers.tick(1);
  await flush();
  assert.notEqual(outcome, undefined, `has not ended at ${ms} ms`);
  return outcome;
}

test("the fleet's tool list gives up after 15 seconds and the chat goes on without fleet tools", async () => {
  const calls = serve();
  assert.deepEqual(await endsAt(QUICK, loadFleetMcpTools()), { value: [] });
  assert.equal(calls[0].url, `${BACKEND}/api/fleet-tools`);
});

test("the saved transcript of a continued chat gives up after 15 seconds and counts as not found", async () => {
  const calls = serve();
  assert.deepEqual(await endsAt(QUICK, loadTranscript(CONTEXT_ID)), { value: null });
  assert.equal(calls[0].url, `${BACKEND}/api/sessions/${CONTEXT_ID}`);
});

test("saving a session gives up after 15 seconds and the save is dropped quietly", async () => {
  const calls = serve();
  assert.deepEqual(await endsAt(QUICK, saveSession(CONTEXT_ID, [], "title")), { value: undefined });
  assert.equal(calls[0].method, "PUT");
  assert.deepEqual(state.errors, []);
});

test("the plan report gives up after 60 seconds and says the backend could not be reached", async () => {
  serve();
  assert.deepEqual(await endsAt(LONG, showPlanStatus(PLAN_ID)), { value: undefined });
  assert.equal(state.errors.length, 1);
  assert.match(state.errors[0], new RegExp(`^Could not reach the fleet backend at ${BACKEND}: TimeoutError: Fleet backend did not answer within 60 seconds`));
});

test("approve, reject and stop give up after 60 seconds, return nothing and say the backend could not be reached", async () => {
  const calls = serve();
  assert.deepEqual(await endsAt(LONG, planAction(PLAN_ID, "approve")), { value: null });
  assert.equal(calls[0].method, "POST");
  assert.equal(calls[0].url, `${BACKEND}/api/plans/${PLAN_ID}/approve`);
  assert.match(state.errors[0], /TimeoutError/);
});

test("the plan list of a report gives up after 15 seconds", async () => {
  serve();
  const outcome = await endsAt(QUICK, planReport(PLAN_ID));
  assert.match(outcome.error.message, /did not answer within 15 seconds/);
  assert.equal(outcome.error.name, "TimeoutError");
});

test("the report text of a plan gives up after 60 seconds, not 15", async () => {
  const plan = { id: PLAN_ID, title: "A plan", status: "running", stepsDone: 1, stepsTotal: 3, updatedUtc: "2026-11-30T00:00:00Z" };
  serve((url) => (url === `${BACKEND}/api/plans` ? jsonReply([plan]) : undefined));
  const outcome = await endsAt(LONG, planReport(PLAN_ID));
  assert.equal(outcome.error.name, "TimeoutError");
  assert.match(outcome.error.message, /did not answer within 60 seconds/);
});

test("the watch reports the timeout, then tries the plan list again after five seconds", async () => {
  const calls = serve();
  followPlan(PLAN_ID);
  await flush();
  assert.equal(calls.length, 1);

  test.mock.timers.tick(QUICK - 1);
  await flush();
  assert.deepEqual(state.progressReports, [], "no report before 15 seconds");

  test.mock.timers.tick(1);
  await flush();
  assert.equal(state.progressReports.length, 1);
  assert.equal(state.progressReports[0].message, "Reconnecting to Agent Fleet: Fleet backend did not answer within 15 seconds.");

  test.mock.timers.tick(5000);
  await flush();
  assert.equal(calls.length, 2, "the list was asked again");
  assert.equal(calls[1].url, `${BACKEND}/api/plans`);
});

test("preparing a run-plan call gives up after 15 seconds and says the plan is being sent", async () => {
  const calls = serve();
  const input = { title: "A plan", goal: "Do the thing", steps: [{ title: "Step one", verify: "npm test" }] };
  const outcome = await endsAt(QUICK, new RunPlanTool().prepareInvocation({ input }));
  assert.deepEqual(outcome, { value: { invocationMessage: "Sending the plan to Agent Fleet" } });
  assert.equal(calls[0].method, "POST");
  assert.equal(calls[0].url, `${BACKEND}/api/plans`);
});

test("continue a fleet chat: the chat list gives up after 15 seconds and says so", async () => {
  serve();
  registerChatContinuation({ subscriptions: [], workspaceState: { get: () => undefined, update: async () => undefined } });
  const command = state.commands.get("agentFleet.continueChat");
  assert.deepEqual(await endsAt(QUICK, command()), { value: undefined });
  assert.match(state.errors.at(-1), new RegExp(`^Could not list the fleet's chats at ${BACKEND}/api/sessions: TimeoutError`));
});
