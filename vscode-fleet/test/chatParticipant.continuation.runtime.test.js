// Run with: npm test (compiles first). A continued fleet chat: the saved transcript sent back, the fallback to VS Code's
// history, and the picker behind Continue a fleet chat. The chat handler runs against the stub of the vscode module.

const test = require("node:test");
const assert = require("node:assert/strict");
const harness = require("./support/vscodeHarness.js");
const { BACKEND, state, requests, chatRuns, saves, ev, reply, sentBody, Uri } = harness;
const { takePendingContinuation } = require("../out/chatContinuation.js");
const { CONTEXT, PICKED, userTurn, fleetTurn, chat, distinctRequests, pickConversation, useChatContinuation } = require("./support/chatHandler.js");

harness.installHarness();
useChatContinuation(test);

test("a continued chat sends the fleet's saved transcript, fresh instructions and the new message", async () => {
  state.workspaceFolders = [{ uri: Uri.file("/example/workspace") }];
  state.files.set("/example/workspace/.github/copilot-instructions.md", "Use two-space indents.");
  state.transcripts.set(CONTEXT, [
    { id: "web-1", role: "user", content: "Earlier question from the web UI" },
    { id: "web-2", role: "assistant", content: "Earlier answer from the web UI" },
    { id: "old-instructions", role: "system", content: "Workspace custom instructions (.github/copilot-instructions.md):\n\nOld text" },
  ]);
  chatRuns.push(reply(ev.text("Continuing.")));

  const { metadata } = await chat({
    prompt: "Continue from there",
    history: [fleetTurn("Earlier answer", { fleetContextId: CONTEXT, fleetContinued: true })],
  });

  assert.deepEqual(metadata, { fleetContextId: CONTEXT, fleetContinued: true, fleetPlanMode: false });
  const messages = sentBody(0).messages;
  assert.deepEqual(
    messages.map((message) => message.role),
    ["system", "user", "assistant", "user"],
  );
  assert.equal(messages[0].content, "Workspace custom instructions (.github/copilot-instructions.md):\n\nUse two-space indents.");
  assert.equal(messages[1].id, "web-1");
  assert.equal(messages[2].id, "web-2");
  assert.match(messages[3].id, /^3f9c2a4e-[0-9a-f]{8}$/);
  assert.deepEqual(distinctRequests().filter((key) => key.includes("/api/sessions/")), [`GET /api/sessions/${CONTEXT}`, `PUT /api/sessions/${CONTEXT}`]);
  // A continued chat keeps the conversation's own title.
  assert.equal(saves.length, 1);
  assert.equal(saves[0].body.title, null);
  assert.deepEqual(saves[0].body.messages.at(-1), { id: saves[0].body.messages.at(-1).id, role: "assistant", content: "Continuing." });
  assert.match(saves[0].body.messages.at(-1).id, /^3f9c2a4e-[0-9a-f]{8}$/);
});

test("a continued chat whose saved transcript is gone falls back to VS Code's history", async () => {
  chatRuns.push(reply(ev.text("Still here.")));

  await chat({
    prompt: "Second question",
    history: [userTurn("First question"), fleetTurn("First answer", { fleetContextId: CONTEXT, fleetContinued: true })],
  });

  assert.deepEqual(sentBody(0).messages, [
    { id: "3f9c2a4e-m0", role: "user", content: "First question" },
    { id: "3f9c2a4e-m1", role: "assistant", content: "First answer" },
    { id: "3f9c2a4e-m2", role: "user", content: "Second question" },
  ]);
  assert.equal(saves[0].body.title, null);
});

test("Continue a fleet chat: the next new chat takes the picked conversation, once", async () => {
  state.transcripts.set(PICKED, [
    { id: "s1", role: "user", content: "How should validation errors look?" },
    { id: "s2", role: "assistant", content: "Show them inline." },
  ]);
  chatRuns.push(reply(ev.text("Got it.")), reply(ev.text("A different chat.")));

  await pickConversation();
  assert.deepEqual(
    state.quickPickLog[0].items.map((item) => item.label),
    ["Signup validation"],
    "only chats with a fleet id are offered",
  );
  assert.deepEqual(
    state.commandLog.map((entry) => entry.name),
    ["workbench.action.chat.newChat", "workbench.action.chat.open"],
  );

  const first = await chat({ prompt: "Also trim whitespace" });
  const second = await chat({ prompt: "A different question" });

  assert.equal(first.metadata.fleetContextId, PICKED);
  assert.equal(first.metadata.fleetContinued, true);
  assert.deepEqual(
    sentBody(0).messages.map((message) => message.role),
    ["user", "assistant", "user"],
  );
  assert.notEqual(second.metadata.fleetContextId, PICKED);
  assert.equal(second.metadata.fleetContinued, false);
  assert.deepEqual(sentBody(1).messages.map((message) => message.role), ["user"]);
  assert.equal(takePendingContinuation(), undefined, "the pick was used up by the first new chat");
  assert.equal(requests.filter((request) => request.method === "GET" && request.url === `${BACKEND}/api/sessions/${PICKED}`).length, 1);
});

test("a pick waits for the next new chat: a chat that already has its own history does not take it", async () => {
  chatRuns.push(reply(ev.text("Own chat.")), reply(ev.text("Picked chat.")));
  await pickConversation();

  const own = await chat({ prompt: "Keep going", history: [fleetTurn("Earlier", { fleetContextId: CONTEXT, fleetContinued: false })] });
  const next = await chat({ prompt: "Now the picked one" });

  assert.equal(own.metadata.fleetContextId, CONTEXT);
  assert.equal(own.metadata.fleetContinued, false);
  assert.equal(next.metadata.fleetContextId, PICKED);
  assert.equal(next.metadata.fleetContinued, true);
});

test("Continue a fleet chat reports a picker that cannot list the chats", async () => {
  state.sessionsUnreachable = true;

  await state.commands.get("agentFleet.continueChat")();

  assert.deepEqual(state.errors, [`Could not list the fleet's chats at ${BACKEND}/api/sessions: TypeError: fetch failed`]);
  assert.equal(state.quickPickLog.length, 0);
});
