// Run with: npm test (compiles first). The @fleet chat when the backend, the event stream or the user's cancel goes
// wrong: what is shown in the chat, and whether anything is saved. The chat handler runs against the stub of the vscode module.

const test = require("node:test");
const assert = require("node:assert/strict");
const harness = require("./support/vscodeHarness.js");
const { BACKEND, state, vscode, chatRuns, saves, ev, sseRun, reply, httpReply, unreachable, makeToken, chatPosts, waitFor, frame } = harness;
const { GUID, READ_FILE, startChat, chat, useChatContinuation } = require("./support/chatHandler.js");

harness.installHarness();
useChatContinuation(test);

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
