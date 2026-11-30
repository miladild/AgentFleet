// Run with: npm test (compiles first). Runs the compiled Fleet Router language model provider against a stub of the
// vscode module and a scripted backend (see test/support/vscodeHarness.js). These tests pin the behaviour as it is:
// the response parts VS Code receives, the tool calls handed back to VS Code, and the requests sent.
const test = require("node:test");
const assert = require("node:assert/strict");
const harness = require("./support/vscodeHarness.js");
const { BACKEND, state, vscode, requests, chatRuns, saves, ev, sseRun, reply, httpReply, unreachable, makeToken, chatPosts, waitFor, Uri } = harness;
const { FleetLanguageModelProvider, toAGUITool } = require("../out/languageModelProvider.js");
const { registerChatContinuation, takePendingContinuation } = require("../out/chatContinuation.js");
const { pickerMessageId } = require("../out/fleetLink.js");
const { CONTEXT_MIME } = require("../out/sessions.js");

harness.installHarness();

const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;
const HEX32 = /^[0-9a-f]{32}$/;
const CONTEXT = "3f9c2a4e-1b7d-4c8e-9a0f-5d6e7f8a9b0c";
const PICKED = "a1b2c3d4-e5f6-4a7b-8c9d-0e1f2a3b4c5d";
const PLAN_ID = "0123456789abcdef0123456789abcdef";
const MODEL = { id: "fleet-router" };
const READ_FILE = { name: "readFile", description: "Read a file in the workspace", inputSchema: { type: "object", properties: { path: { type: "string" } } } };

const userMessage = (...texts) => ({ role: vscode.LanguageModelChatMessageRole.User, content: texts.map((text) => new vscode.LanguageModelTextPart(text)) });
const assistantMessage = (...parts) => ({ role: vscode.LanguageModelChatMessageRole.Assistant, content: parts });

// What VS Code receives, in plain form: text, tool calls and data parts.
function describePart(part) {
  if (part instanceof vscode.LanguageModelTextPart) return { text: part.value };
  if (part instanceof vscode.LanguageModelToolCallPart) return { call: { callId: part.callId, name: part.name, input: part.input } };
  if (part instanceof vscode.LanguageModelDataPart) return { data: { mimeType: part.mimeType, json: JSON.parse(new TextDecoder().decode(part.data)) } };
  return { other: part };
}

function collectingProgress() {
  const parts = [];
  return { parts, report: (part) => parts.push(describePart(part)) };
}

const textOf = (parts) => parts.filter((part) => "text" in part).map((part) => part.text).join("");

// One response from the provider, with the parts VS Code was given.
async function answer(messages, options = {}, token = makeToken()) {
  const progress = collectingProgress();
  await new FleetLanguageModelProvider().provideLanguageModelChatResponse(
    MODEL,
    messages,
    { toolMode: vscode.LanguageModelChatToolMode.Auto, tools: [], ...options },
    progress,
    token,
  );
  return progress.parts;
}

const sentBody = (index) => chatPosts()[index].body;

const memento = {
  data: new Map(),
  get(key) {
    return this.data.get(key);
  },
  update(key, value) {
    if (value === undefined) this.data.delete(key);
    else this.data.set(key, value);
    return Promise.resolve();
  },
};

test.beforeEach(() => {
  memento.data.clear();
  takePendingContinuation();
  registerChatContinuation({ subscriptions: [], workspaceState: memento });
});

test("the provider offers one model, Fleet Router, that can call tools; the tool mapping fills in empty schemas", () => {
  const [model] = new FleetLanguageModelProvider().provideLanguageModelChatInformation();

  assert.equal(model.id, "fleet-router");
  assert.equal(model.name, "Fleet Router");
  assert.deepEqual(model.capabilities, { toolCalling: true, imageInput: false });
  assert.deepEqual(toAGUITool({ name: "x", description: "d", inputSchema: undefined }), {
    name: "x",
    description: "d",
    parameters: { type: "object", properties: {} },
  });
});

test("a plain reply is streamed to VS Code as text, and the request is not recorded (no chat id)", async () => {
  chatRuns.push(reply(ev.text("Hello"), ev.text(" there")));

  const parts = await answer([userMessage("What is the fleet doing?"), assistantMessage(new vscode.LanguageModelTextPart("Nothing yet.")), userMessage("Start the tests")]);

  assert.deepEqual(parts, [{ text: "Hello" }, { text: " there" }]);
  assert.equal(chatPosts().length, 1);
  const body = sentBody(0);
  assert.match(body.threadId, HEX32, "a request with no chat id gets an id without hyphens, so the backend does not journal it");
  assert.equal(typeof body.runId, "string");
  assert.deepEqual(body.tools, []);
  assert.deepEqual(body.context, []);
  assert.deepEqual(body.forwardedProps, { fleetSurface: "vscode-model" });
  assert.deepEqual(body.state, {});
  assert.deepEqual(
    body.messages.map((message) => [message.role, message.content]),
    [
      ["user", "What is the fleet doing?"],
      ["assistant", "Nothing yet."],
      ["user", "Start the tests"],
    ],
  );
  body.messages.forEach((message) => assert.match(message.id, GUID));
  assert.equal(saves.length, 0, "the provider never saves a conversation itself");
});

test("a tool call from the fleet is handed to VS Code as a tool call part, once", async () => {
  chatRuns.push(
    reply(
      ev.toolStart("call-9", "readFile"),
      ev.toolArgs("call-9", '{"path":'),
      ev.toolArgs("call-9", '"a.md"}'),
      ev.toolEnd("call-9"),
    ),
  );

  const parts = await answer([userMessage("Read a.md")], { tools: [READ_FILE] });

  assert.deepEqual(parts, [{ call: { callId: "call-9", name: "readFile", input: { path: "a.md" } } }]);
  assert.deepEqual(sentBody(0).tools, [{ name: "readFile", description: READ_FILE.description, parameters: READ_FILE.inputSchema }]);
});

test("a tool call that never gets an end event is handed over when the stream ends, still once", async () => {
  chatRuns.push(sseRun([ev.started(), ev.toolStart("call-4", "readFile"), ev.toolArgs("call-4", '{"path":"b.md"}'), ev.finished()]));

  const parts = await answer([userMessage("Read b.md")], { tools: [READ_FILE] });

  assert.deepEqual(parts, [{ call: { callId: "call-4", name: "readFile", input: { path: "b.md" } } }]);
});

test("only tools VS Code offered are handed over; a plan result is shown as the plan text", async () => {
  chatRuns.push(
    reply(
      ev.toolStart("c1", "searchCode"),
      ev.toolArgs("c1", '{"query":"x"}'),
      ev.toolEnd("c1"),
      ev.toolStart("p1", "propose_plan"),
      ev.toolResult("p1", `Plan saved.\n\n# Slug plan\n\n1. Do it [plan:${PLAN_ID}]`),
    ),
  );

  const parts = await answer([userMessage("Plan it")], { tools: [READ_FILE] });

  assert.deepEqual(parts, [{ text: "\n\n---\n\n# Slug plan\n\n1. Do it\n\n" }]);
});

test("tool arguments that are not a JSON object are reported as text, and no call is made", async () => {
  chatRuns.push(
    reply(
      ev.toolStart("c2", "readFile"),
      ev.toolArgs("c2", "[1,2]"),
      ev.toolEnd("c2"),
      ev.toolStart("c3", "readFile"),
      ev.toolArgs("c3", "{bad"),
      ev.toolEnd("c3"),
    ),
  );

  const parts = await answer([userMessage("Read it")], { tools: [READ_FILE] });

  assert.equal(parts.length, 2);
  assert.equal(parts[0].text, "\n\nFleet returned invalid arguments for tool readFile: Error: Tool arguments must be a JSON object.");
  // The parser's own wording differs between Node versions, so only its kind is pinned here.
  assert.match(parts[1].text, /^\n\nFleet returned invalid arguments for tool readFile: SyntaxError: /);
});

test("earlier tool calls and tool results in VS Code's history are sent as readable text", async () => {
  chatRuns.push(reply(ev.text("Ok.")));

  await answer([
    userMessage("Read a.md"),
    assistantMessage(new vscode.LanguageModelToolCallPart("call-1", "readFile", { path: "a.md" })),
    { role: vscode.LanguageModelChatMessageRole.User, content: [new vscode.LanguageModelToolResultPart("call-1", [new vscode.LanguageModelTextPart("contents")])] },
    { role: vscode.LanguageModelChatMessageRole.User, content: [new vscode.LanguageModelToolResultPart("call-2", [])] },
  ]);

  assert.deepEqual(
    sentBody(0).messages.map((message) => [message.role, message.content]),
    [
      ["user", "Read a.md"],
      ["assistant", 'Previous tool call (readFile):\n{"path":"a.md"}'],
      ["user", "Result from previous tool call call-1:\ncontents"],
      ["user", "Result from previous tool call call-2:\n(no text result)"],
    ],
  );
});

test("a required tool call with no tools is refused before anything is sent", async () => {
  await assert.rejects(
    answer([userMessage("Do it")], { toolMode: vscode.LanguageModelChatToolMode.Required, tools: [] }),
    /Fleet Router received a required tool call, but VS Code supplied no tools\./,
  );
  assert.equal(requests.length, 0);
});

test("a required tool call with tools asks the fleet to call one of them before it answers", async () => {
  chatRuns.push(reply(ev.toolStart("c5", "readFile"), ev.toolArgs("c5", '{"path":"c.md"}'), ev.toolEnd("c5")));

  const parts = await answer([userMessage("Read c.md")], { toolMode: vscode.LanguageModelChatToolMode.Required, tools: [READ_FILE] });

  assert.deepEqual(sentBody(0).messages[0], {
    id: sentBody(0).messages[0].id,
    role: "system",
    content: "The caller requires a tool call. Before giving a final answer, call one of the tools listed in this request.",
  });
  assert.deepEqual(parts, [{ call: { callId: "c5", name: "readFile", input: { path: "c.md" } } }]);
});

test("a fleet error is reported as text in the response, after the text so far", async () => {
  chatRuns.push(sseRun([ev.started(), ev.text("Partly"), ev.runError("model unavailable"), ev.finished()]));

  const parts = await answer([userMessage("Go")]);

  assert.deepEqual(parts, [{ text: "Partly" }, { text: '\n\nAgent Fleet error: Fleet backend error: "model unavailable"' }]);
});

test("an HTTP error or an unreachable backend is reported as text in the response", async () => {
  chatRuns.push(httpReply(502, "bad gateway details"));
  assert.deepEqual(await answer([userMessage("Go")]), [{ text: "\n\nAgent Fleet error: Fleet backend returned HTTP 502: bad gateway details" }]);

  // Unlike the chat handler, the provider words an error by its message alone (no "TypeError:" prefix).
  chatRuns.push(unreachable("fetch failed"));
  assert.deepEqual(await answer([userMessage("Go")]), [{ text: "\n\nAgent Fleet error: fetch failed" }]);
});

test("cancelling while the reply streams stops it quietly: no error text, and the request is aborted", async () => {
  const token = makeToken();
  const run = sseRun([ev.started(), ev.text("Part one")], { holdOpen: true });
  chatRuns.push(run);
  const progress = collectingProgress();

  const running = new FleetLanguageModelProvider().provideLanguageModelChatResponse(
    MODEL,
    [userMessage("Go")],
    { toolMode: vscode.LanguageModelChatToolMode.Auto, tools: [] },
    progress,
    token,
  );
  await waitFor(() => progress.parts.length === 1, "the first text");
  token.cancel();
  await running;

  assert.deepEqual(progress.parts, [{ text: "Part one" }]);
  assert.equal(run.closed, true, "the body was closed by the abort");
});

test("a token cancelled before the call still sends one request, whose body is cancelled before it is read", async () => {
  const token = makeToken();
  token.cancel();
  const run = sseRun([ev.started(), ev.text("never shown")], { holdOpen: true });
  chatRuns.push(run);

  const parts = await answer([userMessage("Go")], {}, token);

  assert.deepEqual(parts, []);
  assert.equal(chatPosts().length, 1);
  assert.equal(run.cancelled, true);
});

test("a linked chat (Continue a fleet chat, with the model picker) joins that conversation, and unlinking stops it", async () => {
  state.workspaceFolders = [{ uri: Uri.file("/example/workspace") }];
  state.sessionList = [{ id: PICKED, title: "Signup validation", updatedAtUtc: "2026-11-30T09:00:00Z", messageCount: 4 }];
  state.quickPick = (items, options) => (options.title === "Continue a fleet chat" ? items[0] : items.find((item) => item.value === "model"));
  await state.commands.get("agentFleet.continueChat")();
  chatRuns.push(reply(ev.text("Linked.")), reply(ev.text("Not linked.")));

  const messages = [userMessage("Where are we?"), assistantMessage(new vscode.LanguageModelTextPart("Halfway."))];
  const linked = await answer(messages);

  assert.deepEqual(linked, [{ text: "Linked." }]);
  assert.equal(sentBody(0).threadId, PICKED);
  assert.deepEqual(sentBody(0).forwardedProps, { fleetSurface: "vscode-model", fleetTranscript: "journal" });
  assert.deepEqual(sentBody(0).context, [
    { description: "The project folder the user is working in (open in VS Code)", value: "/example/workspace" },
  ]);
  assert.deepEqual(
    sentBody(0).messages.map((message) => message.id),
    [pickerMessageId("user", "Where are we?"), pickerMessageId("assistant", "Halfway.")],
    "a replayed message keeps its id, so it is not recorded twice",
  );
  assert.equal(saves.length, 0);

  await state.commands.get("agentFleet.unlinkModelPicker")();
  await answer([userMessage("Where are we now?")]);

  assert.match(sentBody(1).threadId, HEX32);
  assert.deepEqual(sentBody(1).forwardedProps, { fleetSurface: "vscode-model" });
});

test("with the context carrier on, a new chat gets its own id in an invisible data part, and a later turn keeps it", async () => {
  state.config.agentFleet = { ...state.config.agentFleet, contextCarrier: true };
  chatRuns.push(reply(ev.text("First.")), reply(ev.text("Second.")));

  const first = await answer([userMessage("Hi")]);
  const carriedId = sentBody(0).threadId;

  assert.match(carriedId, GUID);
  assert.deepEqual(first, [{ text: "First." }, { data: { mimeType: CONTEXT_MIME, json: { fleetContextId: carriedId } } }]);
  assert.deepEqual(sentBody(0).messages.map((message) => message.id), [`${carriedId.slice(0, 8)}-m0`]);

  const second = await answer([
    userMessage("Hi"),
    assistantMessage(vscode.LanguageModelDataPart.json({ fleetContextId: CONTEXT }, CONTEXT_MIME)),
    userMessage("More"),
  ]);

  assert.equal(sentBody(1).threadId, CONTEXT);
  assert.deepEqual(second, [{ text: "Second." }, { data: { mimeType: CONTEXT_MIME, json: { fleetContextId: CONTEXT } } }]);
  // A message that is only the carried id is not sent; the two that are get the chat's own positions.
  assert.deepEqual(sentBody(1).messages.map((message) => [message.id, message.content]), [
    ["3f9c2a4e-m0", "Hi"],
    ["3f9c2a4e-m1", "More"],
  ]);
});

test("counting tokens takes about four characters per token, for text and for a message", async () => {
  const provider = new FleetLanguageModelProvider();

  assert.equal(await provider.provideTokenCount(MODEL, "abcdefgh"), 2);
  assert.equal(await provider.provideTokenCount(MODEL, userMessage("abcde", "f")), 2);
});
