// Helpers shared by the @fleet chat handler tests (test/chatParticipant*.runtime.test.js): one chat turn, the VS Code
// chat history it is given, the conversation picker, and the "Continue a fleet chat" registration.
const { BACKEND, state, vscode, requests, makeToken, recordingStream } = require("./vscodeHarness.js");
const { fleetChatHandler } = require("../../out/chatParticipant.js");
const { registerChatContinuation, takePendingContinuation } = require("../../out/chatContinuation.js");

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
// command table before each test). Call once at the top of each chat test file.
function useChatContinuation(testApi) {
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

  testApi.beforeEach(() => {
    memento.data.clear();
    takePendingContinuation();
    registerChatContinuation({ subscriptions: [], workspaceState: memento });
  });
}

module.exports = {
  GUID,
  CONTEXT,
  PICKED,
  PLAN_ID,
  READ_FILE,
  userTurn,
  fleetTurn,
  startChat,
  chat,
  distinctRequests,
  pickConversation,
  useChatContinuation,
};
