// Run with: npm test (compiles first). Runs the compiled @fleet chat handler against a stub of the vscode module and a
// scripted backend (see test/support/vscodeHarness.js). These tests pin the behaviour as it is: what is streamed to
// the chat, the result metadata, and the requests sent to the backend.

const test = require("node:test");
const assert = require("node:assert/strict");
const harness = require("./support/vscodeHarness.js");
const { state, vscode, unexpected, chatRuns, saves, ev, reply, chatPosts, sentBody, Uri } = harness;
const { GUID, READ_FILE, chat, distinctRequests, useChatContinuation } = require("./support/chatHandler.js");

harness.installHarness();
useChatContinuation(test);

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
