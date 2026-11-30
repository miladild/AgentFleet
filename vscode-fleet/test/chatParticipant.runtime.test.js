// Run with: npm test (compiles first). Runs the compiled @fleet chat handler against a stub of the vscode module and a
// scripted backend (see test/support/vscodeHarness.js). These tests pin the behaviour as it is: what is streamed to
// the chat, the result metadata, and the requests sent to the backend.
const test = require("node:test");
const assert = require("node:assert/strict");
const harness = require("./support/vscodeHarness.js");
const { BACKEND, state, vscode, requests, unexpected, chatRuns, decisions, saves, ev, sseRun, reply, httpReply, unreachable, makeToken, recordingStream, chatPosts, waitFor, Uri } = harness;
const { fleetChatHandler } = require("../out/chatParticipant.js");
const { registerChatContinuation, takePendingContinuation } = require("../out/chatContinuation.js");

harness.installHarness();

const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;
const CONTEXT = "3f9c2a4e-1b7d-4c8e-9a0f-5d6e7f8a9b0c"; // a conversation this chat already has (in its history)
const PICKED = "a1b2c3d4-e5f6-4a7b-8c9d-0e1f2a3b4c5d"; // a fleet conversation picked with "Continue a fleet chat"
const PLAN_ID = "0123456789abcdef0123456789abcdef";
const READ_FILE = {
  name: "readFile",
  description: "Read a file in the workspace",
  inputSchema: { type: "object", properties: { path: { type: "string" } } },
};

// The VS Code chat state of a fleet chat: its earlier turns, as VS Code gives them to the participant.
const userTurn = (prompt, command) => new vscode.ChatRequestTurn(prompt, command);
const fleetTurn = (text, metadata = {}) => new vscode.ChatResponseTurn([{ value: { value: text } }], { metadata });

// Runs one chat turn of @fleet and returns what it wrote, the metadata it returned and the token it was given.
function startChat({ prompt = "Add input validation", command, history = [], token = makeToken() } = {}) {
  const stream = recordingStream();
  const request = { prompt, command, references: [], toolInvocationToken: { session: "tool-session" } };
  const done = fleetChatHandler(request, { history }, stream, token).then((result) => ({
    result,
    metadata: result.metadata,
    stream,
    token,
    text: stream.markdownText(),
  }));
  return { stream, done };
}

const chat = (options) => startChat(options).done;

const distinctRequests = () => [...new Set(requests.map((request) => `${request.method} ${request.url.replace(BACKEND, "")}`))].sort();

// The contents of the chat request sent by the handler: its messages, its thread and the rest of the body.
const sentBody = (index) => chatPosts()[index].body;

// The conversation to continue: a transcript the fleet keeps, and a picker that chooses it.
async function pickConversation(id = PICKED) {
  state.sessionList = [
    { id, title: "Signup validation", updatedAtUtc: "2026-11-30T09:00:00Z", messageCount: 4 },
    { id: "not-a-guid", title: "Local only", updatedAtUtc: "2026-11-30T08:00:00Z", messageCount: 1 },
  ];
  state.quickPick = (items, options) => {
    if (options.title === "Continue a fleet chat") return items.find((item) => item.session?.id === id);
    return items.find((item) => item.value === "fleet");
  };
  await state.commands.get("agentFleet.continueChat")();
}

// "Continue a fleet chat" is registered the way the extension does at activation, once per test (the harness resets the
// command table before each test).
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

test("the stub refuses a URL the test did not script, and the record shows it", async () => {
  await assert.rejects(fetch("https://api.example.test/v1/models"), /unexpected request in a test/);
  assert.deepEqual(unexpected, ["GET https://api.example.test/v1/models"]);
  unexpected.length = 0; // this test checks the guard itself, so it clears the record it caused
});

test("a plain reply streams the text, returns the chat's metadata, and saves the conversation", async () => {
  chatRuns.push(reply(ev.text("Hello"), ev.text(", world")));

  const { metadata, stream, text } = await chat({ prompt: "Say hello to the team in one line" });

  assert.equal(text, "Hello, world");
  assert.deepEqual(stream.progressTexts(), []);
  assert.deepEqual(Object.keys(metadata).sort(), ["fleetContextId", "fleetContinued", "fleetPlanMode"]);
  assert.match(metadata.fleetContextId, GUID);
  assert.equal(metadata.fleetContinued, false);
  assert.equal(metadata.fleetPlanMode, false);

  const prefix = metadata.fleetContextId.slice(0, 8);
  assert.equal(chatPosts().length, 1);
  const body = sentBody(0);
  assert.equal(body.threadId, metadata.fleetContextId);
  assert.equal(typeof body.runId, "string");
  assert.deepEqual(body.tools, []);
  assert.deepEqual(body.context, []);
  assert.deepEqual(body.forwardedProps, { fleetSurface: "vscode" });
  assert.deepEqual(body.state, {});
  assert.deepEqual(body.messages, [{ id: `${prefix}-m0`, role: "user", content: "Say hello to the team in one line" }]);

  // The conversation is saved once, titled from the first message, with the streamed answer as its last message.
  assert.equal(saves.length, 1);
  assert.equal(saves[0].id, metadata.fleetContextId);
  assert.equal(saves[0].body.title, "Say hello to the team in one line");
  assert.deepEqual(saves[0].body.messages.at(-1), { id: `${prefix}-m1`, role: "assistant", content: "Hello, world" });

  assert.deepEqual(distinctRequests(), [
    "GET /api/approvals",
    "GET /api/fleet-tools",
    "POST /",
    `PUT /api/sessions/${metadata.fleetContextId}`,
  ]);
  assert.equal(state.commandLog.length, 0, "the whole chat is not read unless the setting allows it");
});

test("the workspace's instructions file is sent first, once per turn", async () => {
  state.workspaceFolders = [{ uri: Uri.file("/example/workspace") }];
  state.files.set("/example/workspace/.github/copilot-instructions.md", "Use two-space indents.");
  chatRuns.push(reply(ev.text("Noted.")));

  await chat({ prompt: "Add a helper" });

  const [instructions, turn] = sentBody(0).messages;
  assert.equal(instructions.role, "system");
  assert.equal(instructions.content, "Workspace custom instructions (.github/copilot-instructions.md):\n\nUse two-space indents.");
  assert.equal(turn.role, "user");
});

test("a tool the extension runs is sent back, round after round, until the fleet answers", async () => {
  state.tools = [READ_FILE];
  state.invokeTool = async (name, options) => ({ content: [new vscode.LanguageModelTextPart(`contents of ${options.input.path}`)] });
  chatRuns.push(
    reply(ev.text("Let me read it. "), ev.toolStart("call-1", "readFile"), ev.toolArgs("call-1", '{"path":"notes.md"}'), ev.toolEnd("call-1")),
    reply(ev.toolStart("call-2", "readFile"), ev.toolArgs("call-2", '{"path":"todo.md"}'), ev.toolEnd("call-2")),
    reply(ev.text("Done: both files read.")),
  );

  const { metadata, stream, text } = await chat({ prompt: "Summarise the notes" });

  assert.equal(chatPosts().length, 3);
  assert.deepEqual(
    state.toolCalls.map((call) => [call.name, call.options.input]),
    [
      ["readFile", { path: "notes.md" }],
      ["readFile", { path: "todo.md" }],
    ],
  );
  assert.deepEqual(state.toolCalls[0].options.toolInvocationToken, { session: "tool-session" });

  // Each later request carries the tool results so far, as tool messages after the user's message.
  assert.deepEqual(
    sentBody(1).messages.map((message) => message.role),
    ["user", "tool"],
  );
  assert.equal(sentBody(1).messages[1].content, "contents of notes.md");
  assert.equal(sentBody(1).messages[1].toolCallId, "call-1");
  assert.deepEqual(
    sentBody(2).messages.map((message) => message.role),
    ["user", "tool", "tool"],
  );
  assert.equal(sentBody(2).messages[2].toolCallId, "call-2");

  assert.deepEqual(stream.progressTexts(), ["Running readFile (VS Code tool)...", "Running readFile (VS Code tool)..."]);
  assert.match(text, /\*\*Tool: `readFile`\*\* — path=notes\\\.md/);
  assert.match(text, /contents of notes\.md/);
  assert.match(text, /Let me read it\. /);
  assert.match(text, /Done: both files read\.$/);
  assert.equal(saves.length, 1);
  assert.deepEqual(
    saves[0].body.messages.map((message) => message.role),
    ["user", "tool", "tool", "assistant"],
  );
  assert.equal(saves[0].body.messages.at(-1).content, "Let me read it. Done: both files read.");
  assert.equal(metadata.fleetContinued, false);
});

test("the tool loop stops at six rounds, and the sixth tool result is kept but never sent", async () => {
  state.tools = [READ_FILE];
  state.invokeTool = async () => ({ content: [new vscode.LanguageModelTextPart("again")] });
  for (let round = 1; round <= 7; round++) {
    chatRuns.push(reply(ev.text(`Round ${round}. `), ev.toolStart(`call-${round}`, "readFile"), ev.toolArgs(`call-${round}`, '{"path":"loop.md"}'), ev.toolEnd(`call-${round}`)));
  }

  const { stream } = await chat({ prompt: "Keep reading" });

  assert.equal(chatPosts().length, 6, "one request per round, six at most");
  assert.equal(state.toolCalls.length, 6, "the tool runs in the sixth round too");
  assert.deepEqual(
    sentBody(5).messages.map((message) => message.role),
    ["user", "tool", "tool", "tool", "tool", "tool"],
  );
  assert.equal(chatRuns.length, 1, "the seventh scripted reply is never asked for");
  assert.equal(saves.length, 1);
  assert.deepEqual(
    saves[0].body.messages.map((message) => message.role),
    ["user", "tool", "tool", "tool", "tool", "tool", "tool", "assistant"],
  );
  assert.equal(saves[0].body.messages.at(-1).content, "Round 1. Round 2. Round 3. Round 4. Round 5. Round 6. ");
  assert.equal(stream.progressTexts().length, 6);
});

test("a tool that throws is reported to the fleet as an error text, and the loop goes on", async () => {
  state.tools = [READ_FILE];
  state.invokeTool = async () => {
    throw new Error("disk offline");
  };
  chatRuns.push(reply(ev.toolStart("call-1", "readFile"), ev.toolArgs("call-1", '{"path":"a.md"}'), ev.toolEnd("call-1")), reply(ev.text("Recovered without it.")));

  const { text, stream } = await chat({ prompt: "Read a.md" });

  assert.equal(chatPosts().length, 2);
  const toolMessage = sentBody(1).messages.at(-1);
  assert.equal(toolMessage.role, "tool");
  assert.equal(toolMessage.content, 'Error running tool "readFile": Error: disk offline');
  assert.match(text, /Error running tool "readFile": Error: disk offline/);
  assert.match(text, /Recovered without it\.$/);
  assert.deepEqual(stream.progressTexts(), ["Running readFile (VS Code tool)..."]);
});

test("tool arguments that are not JSON stop the tool from running and are reported to the fleet", async () => {
  state.tools = [READ_FILE];
  chatRuns.push(reply(ev.toolStart("call-1", "readFile"), ev.toolArgs("call-1", "{not json"), ev.toolEnd("call-1")), reply(ev.text("Fine.")));

  await chat({ prompt: "Read it" });

  assert.equal(state.toolCalls.length, 0);
  assert.match(sentBody(1).messages.at(-1).content, /^Error running tool "readFile": SyntaxError/);
});

test("a tool the backend runs is shown in the chat and is not sent back", async () => {
  state.tools = [READ_FILE];
  chatRuns.push(
    reply(
      ev.toolStart("call-7", "searchCode"),
      ev.toolArgs("call-7", '{"query":"slugify"}'),
      ev.toolResult("call-7", "3 matches in src/slug.js"),
    ),
  );

  const { text, stream } = await chat({ prompt: "Find slugify" });

  assert.equal(chatPosts().length, 1);
  assert.equal(state.toolCalls.length, 0);
  assert.deepEqual(stream.progressTexts(), ["Running searchCode..."]);
  assert.match(text, /\*\*Tool: `searchCode`\*\* — query=slugify/);
  assert.match(text, /3 matches in src\/slug\.js/);
});

test("a proposed plan is shown with approve, reject and watch buttons", async () => {
  chatRuns.push(
    reply(
      ev.toolStart("call-p", "propose_plan"),
      ev.toolArgs("call-p", "{}"),
      ev.toolResult("call-p", `Plan saved.\n\n# Add slugify helper\n\n1. Write the helper [plan:${PLAN_ID}]`),
    ),
  );

  const { text, stream, metadata } = await chat({ prompt: "Plan the slug helper", command: "plan" });

  assert.equal(text.split("Plan saved.").length, 1, "the text before the plan heading is not shown");
  assert.match(text, /^\n\n---\n\n# Add slugify helper\n\n1\. Write the helper\n\n$/);
  // The live-view button of a /plan comes first, then the buttons of the proposal.
  assert.deepEqual(stream.buttons(), [
    { command: "agentFleet.watchPlan", title: "Watch it live", arguments: [null, metadata.fleetContextId] },
    { command: "agentFleet.approvePlan", title: "Approve and run", arguments: [PLAN_ID] },
    { command: "agentFleet.rejectPlan", title: "Reject", arguments: [PLAN_ID] },
    { command: "agentFleet.watchPlan", title: "Watch it live", arguments: [PLAN_ID] },
  ]);
});

test("a plan that was not saved shows nothing, and the chat goes on", async () => {
  chatRuns.push(reply(ev.toolStart("call-p", "propose_plan"), ev.toolResult("call-p", "Could not draw the diagram."), ev.text("I will retry.")));

  const { text, stream, metadata } = await chat({ prompt: "Plan it", command: "plan" });

  assert.deepEqual(stream.buttons(), [{ command: "agentFleet.watchPlan", title: "Watch it live", arguments: [null, metadata.fleetContextId] }]);
  assert.equal(text, "I will retry.");
});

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

test("/status shows the plan that matters now, its buttons, and the others that are waiting", async () => {
  state.plans = [
    { id: PLAN_ID, title: "Add slugify helper", status: "running", stepsDone: 1, stepsTotal: 3, updatedUtc: "2026-11-30T10:00:00Z" },
    { id: "fedcba9876543210fedcba9876543210", title: "Old refactor", status: "awaiting-approval", stepsDone: 0, stepsTotal: 2, updatedUtc: "2026-11-29T10:00:00Z" },
  ];
  state.reports.set(PLAN_ID, `# Add slugify helper\n\nStatus: running.\n[plan:${PLAN_ID}]`);

  const { metadata, stream, text } = await chat({ command: "status", prompt: "" });

  assert.equal(chatPosts().length, 0);
  assert.match(text, /^# Add slugify helper\n\nStatus: running\.\n\n/);
  assert.match(text, /Also: Old refactor \(awaiting approval, 0 of 2 steps\)\./);
  assert.deepEqual(stream.buttons(), [
    { command: "agentFleet.stopPlan", title: "Stop it", arguments: [PLAN_ID] },
    { command: "agentFleet.watchPlan", title: "Watch it live", arguments: [PLAN_ID] },
    { command: "agentFleet.showPlan", title: "Open the report", arguments: [PLAN_ID] },
  ]);
  assert.deepEqual(distinctRequests(), ["GET /api/plans", `GET /api/plans/${PLAN_ID}/report`]);
  // /status returns before the plan-mode flag is set, so its metadata has only the chat's id and continued flag.
  assert.deepEqual(Object.keys(metadata).sort(), ["fleetContextId", "fleetContinued"]);
});

test("/status with no plans says so and asks for nothing more", async () => {
  const { stream } = await chat({ command: "status", prompt: "" });

  assert.match(stream.markdownText(), /^There are no plans yet\. Start one with `@fleet \/plan`/);
  assert.deepEqual(stream.buttons(), []);
  assert.deepEqual(distinctRequests(), ["GET /api/plans"]);
});

test("/status when the backend cannot be reached says where it looked", async () => {
  state.plansUnreachable = true;

  const { text } = await chat({ command: "status", prompt: "" });

  assert.equal(text, `Could not reach the fleet backend at ${BACKEND}: TypeError: fetch failed`);
});

test("/plan with nothing to plan explains the command and sends nothing", async () => {
  const { text, metadata } = await chat({ command: "plan", prompt: "   " });

  assert.match(text, /^Say what to plan, for example `@fleet \/plan add input validation/);
  assert.equal(requests.length, 0);
  // Unlike /status, this early return comes after the plan-mode flag is set.
  assert.deepEqual(Object.keys(metadata).sort(), ["fleetContextId", "fleetContinued", "fleetPlanMode"]);
  assert.equal(metadata.fleetPlanMode, true);
});

test("/plan with a request turns on plan mode for this chat, shows the progress and the live-view button", async () => {
  chatRuns.push(reply(ev.text("Plan drafted.")));

  const { metadata, stream, text } = await chat({ command: "plan", prompt: "add input validation to the signup form" });

  assert.equal(metadata.fleetPlanMode, true);
  assert.deepEqual(stream.progressTexts(), [
    "Planning: the strongest machine is reading the code. Nothing is changed until you approve the plan.",
  ]);
  assert.deepEqual(stream.buttons(), [{ command: "agentFleet.watchPlan", title: "Watch it live", arguments: [null, metadata.fleetContextId] }]);
  assert.deepEqual(sentBody(0).forwardedProps, { fleetSurface: "vscode", fleetPlanMode: true });
  assert.equal(text, "Plan drafted.");
});

test("plan mode stays on for the rest of a chat that began with /plan", async () => {
  chatRuns.push(reply(ev.text("Changed step 2.")));
  const history = [
    userTurn("add validation", "plan"),
    fleetTurn("Here is the plan.", { fleetContextId: CONTEXT, fleetContinued: false, fleetPlanMode: true }),
  ];

  const { metadata, stream } = await chat({ prompt: "change step 2 to use zod", history });

  assert.equal(metadata.fleetContextId, CONTEXT);
  assert.equal(metadata.fleetPlanMode, true);
  assert.deepEqual(sentBody(0).forwardedProps, { fleetSurface: "vscode", fleetPlanMode: true });
  assert.deepEqual(stream.buttons(), [{ command: "agentFleet.watchPlan", title: "Watch it live", arguments: [null, CONTEXT] }]);
  // Earlier turns are sent with the ids they keep: the chat's own position, not VS Code's.
  assert.deepEqual(sentBody(0).messages, [
    { id: "3f9c2a4e-m0", role: "user", content: "add validation" },
    { id: "3f9c2a4e-m1", role: "assistant", content: "Here is the plan." },
    { id: "3f9c2a4e-m2", role: "user", content: "change step 2 to use zod" },
  ]);
});

test("run the plan above hands the rest of the chat to the fleet, and puts the clipboard back", async () => {
  state.config.agentFleet.readWholeChat = true;
  state.clipboard = "the user's own clipboard";
  state.wholeChatText = [
    "GitHub Copilot: here is the plan I worked out for the slug helper.",
    "1. Add src/slug.js with a slugify(text) function that lowercases the text, replaces each run of spaces with one dash, drops other punctuation, and returns an empty string for empty input.",
    "2. Add test/slug.test.js that checks spaces, punctuation and the empty string, and run node --test on it.",
    "",
    "@fleet run the plan above",
  ].join("\n");
  chatRuns.push(reply(ev.text("Handed over.")));

  const { metadata, stream, text } = await chat({ prompt: "run the plan above" });

  assert.deepEqual(stream.progressTexts(), [
    "Handing the plan from this chat to the fleet: the strongest machine checks it against the code and turns it into steps for your machines. Nothing is changed until you approve.",
  ]);
  assert.equal(metadata.fleetPlanMode, true);
  const turn = sentBody(0).messages.at(-1).content;
  assert.match(turn, /^run the plan above\n\n---\nEarlier in this VS Code chat, in turns @fleet was not part of/);
  assert.match(turn, /1\. Add src\/slug\.js with a slugify/);
  assert.equal(turn.includes("@fleet run the plan above"), false, "the request itself is cut off the copied chat");
  assert.deepEqual(
    state.commandLog.map((entry) => entry.name),
    ["workbench.action.chat.copyAll"],
  );
  assert.equal(state.clipboard, "the user's own clipboard");
  assert.equal(text, "Handed over.");
});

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

test("a backend that cannot be reached is reported in the chat, and nothing is saved", async () => {
  chatRuns.push(unreachable("fetch failed"));

  const { metadata, text } = await chat({ prompt: "Anyone there?" });

  assert.equal(
    text,
    `Could not reach the fleet backend at ${BACKEND}/ - is it running? Check the "agentFleet.backendUrl" setting if VS Code is on a different machine.\n\nTypeError: fetch failed`,
  );
  assert.match(metadata.fleetContextId, GUID);
  assert.equal(saves.length, 0);
});

test("an HTTP error from the backend is shown with its details", async () => {
  chatRuns.push(httpReply(503, "  Model overloaded, try again  "));
  const first = await chat({ prompt: "Hi" });
  assert.equal(first.text, "Fleet backend returned HTTP 503:\n\nModel overloaded, try again");

  chatRuns.push(httpReply(500, ""));
  const second = await chat({ prompt: "Hi again" });
  assert.equal(second.text, "Fleet backend returned HTTP 500.");

  chatRuns.push(httpReply(500, "x".repeat(2000)));
  const third = await chat({ prompt: "Hi once more" });
  assert.equal(third.text, `Fleet backend returned HTTP 500:\n\n${"x".repeat(1200)}\n... (cut, 800 more characters)`);
  assert.equal(saves.length, 0);
});

test("a run error from the fleet ends the reply: the text so far is kept, and nothing is saved", async () => {
  chatRuns.push(sseRun([ev.started(), ev.text("Partial answer"), ev.runError("model unavailable"), ev.finished()]));

  const { text, metadata } = await chat({ prompt: "Do it" });

  assert.equal(text, 'Partial answer\n\n**Fleet error:** "model unavailable"');
  assert.match(metadata.fleetContextId, GUID);
  assert.equal(chatPosts().length, 1);
  assert.equal(saves.length, 0);
});

test("a stream that breaks off mid-reply shows the error and suggests /status, and nothing is saved", async () => {
  const run = sseRun([ev.started(), ev.text("Half of the")], { holdOpen: true });
  chatRuns.push(run);

  const running = startChat({ prompt: "Long answer" });
  await waitFor(() => running.stream.markdownText() === "Half of the", "the first part of the reply");
  run.fail(new Error("socket hang up"));
  const { text } = await running.done;

  assert.equal(
    text,
    "Half of the\n\n**Agent Fleet stream error:** socket hang up\n\nUse @fleet /status to check whether a plan is still running.",
  );
  assert.equal(chatPosts().length, 1);
  assert.equal(saves.length, 0);
});

test("an abort error from the stream, with no cancellation, ends the reply without a message", async () => {
  const run = sseRun([ev.started(), ev.text("Cut short")], { holdOpen: true });
  chatRuns.push(run);

  const running = startChat({ prompt: "Long answer" });
  await waitFor(() => running.stream.markdownText() === "Cut short", "the first part of the reply");
  const abort = new Error("The operation was aborted");
  abort.name = "AbortError";
  run.fail(abort);
  const { text } = await running.done;

  assert.equal(text, "Cut short");
  assert.equal(saves.length, 0);
});

test("a cancelled chat stops before reading: the request is sent, its body is cancelled, and nothing is written", async () => {
  const token = makeToken();
  token.cancel();
  const run = sseRun([ev.started(), ev.text("never shown")], { holdOpen: true });
  chatRuns.push(run);

  const { text, metadata } = await chat({ prompt: "Never mind", token });

  assert.equal(chatPosts().length, 1);
  assert.equal(run.cancelled, true);
  assert.equal(text, "");
  assert.match(metadata.fleetContextId, GUID);
  assert.equal(saves.length, 0);
});

test("a cancellation takes effect at the next chunk: the chunk that arrives after it is still written", async () => {
  const token = makeToken();
  const run = sseRun([ev.started(), ev.text("Part one. ")], { holdOpen: true });
  chatRuns.push(run);

  const running = startChat({ prompt: "Long answer", token });
  await waitFor(() => running.stream.markdownText() === "Part one. ", "the first chunk");
  token.cancel();
  run.push(ev.text("Part two."));
  const { text } = await running.done;

  assert.equal(text, "Part one. Part two.");
  assert.equal(run.cancelled, true);
  assert.equal(chatPosts().length, 1);
  assert.equal(saves.length, 0);
});

test("a cancellation during a tool run still sends the next round, which is then cancelled before it is read", async () => {
  const token = makeToken();
  state.tools = [READ_FILE];
  state.invokeTool = async () => {
    token.cancel();
    return { content: [new vscode.LanguageModelTextPart("the file")] };
  };
  const second = sseRun([ev.started(), ev.text("should not be shown")], { holdOpen: true });
  chatRuns.push(reply(ev.toolStart("call-1", "readFile"), ev.toolArgs("call-1", '{"path":"a.md"}'), ev.toolEnd("call-1")), second);

  const { text } = await chat({ prompt: "Read it", token });

  assert.equal(state.toolCalls.length, 1);
  assert.equal(state.toolCalls[0].token, token);
  assert.equal(chatPosts().length, 2);
  assert.equal(second.cancelled, true);
  // The tool's result is shown (it ran before the cancellation was seen); the next round's text is not.
  assert.match(text, /\*\*Tool: `readFile`\*\*/);
  assert.equal(text.includes("should not be shown"), false);
  assert.equal(saves.length, 0);
});

test("a request that fails with an abort error is reported as unreachable, even when the user cancelled", async () => {
  const abort = new Error("The operation was aborted");
  abort.name = "AbortError";
  chatRuns.push({ unreachable: abort });
  const token = makeToken();
  token.cancel();

  const { text } = await chat({ prompt: "Hello", token });

  assert.equal(
    text,
    `Could not reach the fleet backend at ${BACKEND}/ - is it running? Check the "agentFleet.backendUrl" setting if VS Code is on a different machine.\n\nAbortError: The operation was aborted`,
  );
});

test("partial and malformed server-sent lines are skipped or waited for, and the rest is streamed", async () => {
  const run = sseRun([ev.started()], { holdOpen: true });
  chatRuns.push(run);

  const running = startChat({ prompt: "Split" });
  run.push(`data: ${JSON.stringify(ev.text("Split "))}`);
  run.push("\n\ndata: not json\n\n: a comment line\nevent: message\n\ndata:\n\n");
  run.push(frame({ type: "STATE_DELTA", delta: [] }));
  run.push(`data: ${JSON.stringify(ev.text("words"))}\n\n`);
  run.push(ev.toolArgs("no-such-call", "{}"));
  run.push(ev.finished());
  run.end();
  const { text } = await running.done;

  assert.equal(text, "Split words");
  assert.equal(saves.length, 1);
  assert.equal(saves[0].body.messages.at(-1).content, "Split words");
});

test("a data line that is valid JSON but not an object (null) is a stream error, not a skipped line", async () => {
  const run = sseRun([ev.started(), ev.text("Before ")], { holdOpen: true });
  chatRuns.push(run);

  const running = startChat({ prompt: "Odd line" });
  await waitFor(() => running.stream.markdownText() === "Before ", "the first chunk");
  run.push("data: null\n\n");
  const { text } = await running.done;

  assert.match(text, /^Before \n\n\*\*Agent Fleet stream error:\*\* Cannot read properties of null/);
  assert.equal(saves.length, 0);
});

function frame(event) {
  return `data: ${JSON.stringify(event)}\n\n`;
}
