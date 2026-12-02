// Run with: npm test (compiles first). The tool calls of a chat that wait for the user's allow or refuse answer, and
// how each answer reaches the backend. The chat handler runs against the stub of the vscode module.

const test = require("node:test");
const assert = require("node:assert/strict");
const harness = require("./support/vscodeHarness.js");
const { state, chatRuns, decisions, ev, sseRun, chatPosts, waitFor } = harness;
const { CONTEXT, PICKED, fleetTurn, chat, useChatContinuation } = require("./support/chatHandler.js");

harness.installHarness();
useChatContinuation(test);

test("a waiting tool call is answered in the chat: Allow approves it, and only this chat's calls are asked about", async () => {
  state.approvals = [
    { id: "appr-1", contextId: CONTEXT, tool: "runShell", arguments: '{"command":"npm test"}', secondsLeft: 30 },
    { id: "appr-2", contextId: PICKED, tool: "writeFile", arguments: "{}", secondsLeft: 30 },
    { id: "appr-3", contextId: CONTEXT, tool: "deleteFile", arguments: "{}", secondsLeft: 0 },
  ];
  state.answerWarning = () => "Allow";
  const held = sseRun([ev.started(), ev.text("Running the tests.")], { holdOpen: true });
  chatRuns.push(held);

  const running = chat({ prompt: "Run the tests", history: [fleetTurn("Earlier answer", { fleetContextId: CONTEXT, fleetContinued: false })] });
  await waitFor(() => decisions.length === 1, "the decision on the waiting call");
  held.push(ev.finished());
  held.end();
  const { text, metadata } = await running;

  assert.deepEqual(decisions, [{ id: "appr-1", decision: "approve" }]);
  assert.deepEqual(state.warnings.map((warning) => warning.message), [
    'Agent Fleet wants to run "runShell" with {"command":"npm test"}. Allow it? No answer in 30 seconds means it is refused.',
  ]);
  assert.deepEqual(state.warnings[0].items, ["Allow", "Refuse"]);
  assert.equal(metadata.fleetContextId, CONTEXT);
  assert.equal(text, "Running the tests.");
  assert.equal(chatPosts()[0].body.threadId, CONTEXT);
});

test("a waiting tool call answered with Refuse is rejected", async () => {
  state.approvals = [{ id: "appr-1", contextId: CONTEXT, tool: "runShell", arguments: "{}", secondsLeft: 12 }];
  state.answerWarning = () => "Refuse";
  const held = sseRun([ev.started(), ev.text("Not running it.")], { holdOpen: true });
  chatRuns.push(held);

  const running = chat({ prompt: "Run it", history: [fleetTurn("Earlier", { fleetContextId: CONTEXT, fleetContinued: false })] });
  await waitFor(() => decisions.length === 1, "the refusal");
  held.push(ev.finished());
  held.end();
  await running;

  assert.deepEqual(decisions, [{ id: "appr-1", decision: "reject" }]);
});

test("a dismissed approval prompt decides nothing", async () => {
  state.approvals = [{ id: "appr-1", contextId: CONTEXT, tool: "runShell", arguments: "{}", secondsLeft: 12 }];
  state.answerWarning = () => undefined;
  const held = sseRun([ev.started(), ev.text("Still waiting.")], { holdOpen: true });
  chatRuns.push(held);

  const running = chat({ prompt: "Run it", history: [fleetTurn("Earlier", { fleetContextId: CONTEXT, fleetContinued: false })] });
  await waitFor(() => state.warnings.length === 1, "the prompt");
  await new Promise((resolve) => setTimeout(resolve, 30));
  held.push(ev.finished());
  held.end();
  await running;

  assert.deepEqual(decisions, []);
});

test("an approval whose call already timed out on the backend is not an error", async () => {
  state.approvals = [{ id: "appr-1", contextId: CONTEXT, tool: "runShell", arguments: "{}", secondsLeft: 12 }];
  state.answerWarning = () => "Allow";
  state.decisionStatus = { "appr-1": 404 };
  const held = sseRun([ev.started(), ev.text("Fine.")], { holdOpen: true });
  chatRuns.push(held);

  const running = chat({ prompt: "Run it", history: [fleetTurn("Earlier", { fleetContextId: CONTEXT, fleetContinued: false })] });
  await waitFor(() => decisions.length === 1, "the decision");
  held.push(ev.finished());
  held.end();
  const { text } = await running;

  assert.equal(text, "Fine.");
});
