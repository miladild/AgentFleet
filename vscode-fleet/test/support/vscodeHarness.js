// Shared harness for the runtime tests (test/*.runtime.test.js). It does three things:
//  - stands in for the "vscode" module, so the compiled extension code can run under plain Node;
//  - replaces the global fetch with one that serves only the backend's routes, scripted per test. Every request is
//    recorded, and a request to any other URL (or an unscripted chat run) fails the test, even when the code under
//    test swallows the error;
//  - offers helpers to script server-sent events and to drive the compiled chat handler and provider.
// Each test file runs in its own process (node --test), so the module stub is installed once per file.
const Module = require("node:module");
const assert = require("node:assert/strict");
const { beforeEach, afterEach } = require("node:test");

const BACKEND = "http://localhost:8000";

// ---------------------------------------------------------------------------------------------------------------------
// The state the stubs read. resetHarness() puts it back to the defaults before every test.
const state = {};

function createEmitter() {
  const listeners = new Set();
  return {
    event: (listener) => {
      listeners.add(listener);
      return { dispose: () => listeners.delete(listener) };
    },
    fire: () => {
      for (const listener of [...listeners]) listener();
    },
  };
}

// A cancellation token like VS Code's: the test cancels it, and listeners hear about it once.
function makeToken() {
  const emitter = createEmitter();
  const token = {
    isCancellationRequested: false,
    onCancellationRequested: emitter.event,
    cancel() {
      if (token.isCancellationRequested) return;
      token.isCancellationRequested = true;
      emitter.fire();
    },
  };
  return token;
}

class Uri {
  constructor(scheme, fsPath) {
    this.scheme = scheme;
    this.fsPath = fsPath;
    this.path = fsPath;
  }
  static file(fsPath) {
    return new Uri("file", fsPath);
  }
  static joinPath(base, ...parts) {
    return new Uri(base.scheme, [base.fsPath, ...parts].join("/"));
  }
}

class LanguageModelTextPart {
  constructor(value) {
    this.value = value;
  }
}

class LanguageModelToolCallPart {
  constructor(callId, name, input) {
    this.callId = callId;
    this.name = name;
    this.input = input;
  }
}

class LanguageModelToolResultPart {
  constructor(callId, content) {
    this.callId = callId;
    this.content = content;
  }
}

class LanguageModelDataPart {
  constructor(data, mimeType) {
    this.data = data;
    this.mimeType = mimeType;
  }
  static json(value, mimeType) {
    return new LanguageModelDataPart(new TextEncoder().encode(JSON.stringify(value)), mimeType);
  }
}

class ChatRequestTurn {
  constructor(prompt, command, participant = "agent-fleet.fleet") {
    this.prompt = prompt;
    this.command = command;
    this.participant = participant;
    this.references = [];
  }
}

class ChatResponseTurn {
  constructor(response, result, participant = "agent-fleet.fleet") {
    this.response = response;
    this.result = result;
    this.participant = participant;
  }
}

class Location {
  constructor(uri, range) {
    this.uri = uri;
    this.range = range;
  }
}

class MarkdownString {
  constructor(value = "") {
    this.value = value;
  }
}

// The one "vscode" object. Compiled modules keep a reference to it, so only its contents are reset, never the object.
const vscode = {
  Uri,
  Location,
  MarkdownString,
  LanguageModelTextPart,
  LanguageModelToolCallPart,
  LanguageModelToolResultPart,
  LanguageModelDataPart,
  ChatRequestTurn,
  ChatResponseTurn,
  LanguageModelChatMessageRole: { User: 1, Assistant: 2 },
  LanguageModelChatToolMode: { Auto: 1, Required: 2 },
  StatusBarAlignment: { Left: 1, Right: 2 },
  ProgressLocation: { Notification: 15 },
  workspace: {
    getConfiguration: (section) => ({
      get: (key, fallback) => {
        const value = (state.config[section] || {})[key];
        return value === undefined ? fallback : value;
      },
    }),
    get workspaceFolders() {
      return state.workspaceFolders;
    },
    fs: {
      readFile: async (uri) => {
        if (!state.files.has(uri.fsPath)) throw new Error(`ENOENT: ${uri.fsPath}`);
        return Buffer.from(state.files.get(uri.fsPath));
      },
    },
    asRelativePath: (uri) => uri.fsPath,
    openTextDocument: async () => ({ getText: () => state.documentText }),
  },
  window: {
    get activeTextEditor() {
      return state.activeTextEditor;
    },
    showWarningMessage: async (message, ...items) => {
      state.warnings.push({ message, items });
      return state.answerWarning(message, items);
    },
    showInformationMessage: async (message) => {
      state.infos.push(message);
    },
    showErrorMessage: async (message) => {
      state.errors.push(message);
    },
    showQuickPick: async (items, options) => {
      state.quickPickLog.push({ items, options });
      return state.quickPick(items, options);
    },
    withProgress: (options, task) => task({ report: (value) => state.progressReports.push(value) }),
    createStatusBarItem: () => {
      const item = {
        text: "",
        tooltip: "",
        command: undefined,
        shown: false,
        show() {
          this.shown = true;
        },
        hide() {
          this.shown = false;
        },
        dispose() {},
      };
      state.statusItems.push(item);
      return item;
    },
  },
  commands: {
    registerCommand: (name, callback) => {
      state.commands.set(name, callback);
      return { dispose: () => state.commands.delete(name) };
    },
    executeCommand: async (name, ...args) => {
      state.commandLog.push({ name, args });
      // "Copy All" copies the whole chat to the clipboard, as the real command does (after a short delay in VS Code).
      if (name === "workbench.action.chat.copyAll" && state.wholeChatText !== null) state.clipboard = state.wholeChatText;
      return undefined;
    },
  },
  env: {
    clipboard: {
      readText: async () => state.clipboard,
      writeText: async (text) => {
        state.clipboard = text;
      },
    },
  },
  lm: {
    get tools() {
      return state.tools;
    },
    invokeTool: async (name, options, token) => {
      state.toolCalls.push({ name, options, token });
      return state.invokeTool(name, options, token);
    },
  },
};

// Installed before any compiled module is loaded: "require('vscode')" gets the stub above.
const originalLoad = Module._load;
Module._load = function loadWithVscodeStub(request, parent, isMain) {
  if (request === "vscode") return vscode;
  return originalLoad.call(this, request, parent, isMain);
};

// ---------------------------------------------------------------------------------------------------------------------
// Recording and the fetch stub.
const requests = [];
const unexpected = [];
const chatRuns = []; // scripted replies to POST <backend>/, used in order
const decisions = []; // approve / reject calls to the approval endpoint
const saves = []; // PUT <backend>/api/sessions/<id>

function abortError() {
  const error = new Error("The operation was aborted");
  error.name = "AbortError";
  return error;
}

function jsonResponse(value, status = 200) {
  return new Response(JSON.stringify(value), { status, headers: { "content-type": "application/json" } });
}

function parseBody(body) {
  if (typeof body !== "string") return body;
  try {
    return JSON.parse(body);
  } catch {
    return body;
  }
}

// A server-sent-events reply the test writes into by hand: events are queued as they are pushed, so a test can hold
// the stream open and decide when the next event (or the end, or an error) arrives.
function sseRun(events = [], { holdOpen = false } = {}) {
  const encoder = new TextEncoder();
  const run = { cancelled: false, closed: false, controller: null, stream: null };
  run.stream = new ReadableStream({
    start(controller) {
      run.controller = controller;
      for (const event of events) controller.enqueue(encoder.encode(frame(event)));
      if (!holdOpen) {
        run.closed = true;
        controller.close();
      }
    },
    cancel() {
      run.cancelled = true;
      run.closed = true;
    },
  });
  run.push = (chunk) => {
    if (!run.closed) run.controller.enqueue(encoder.encode(typeof chunk === "string" ? chunk : frame(chunk)));
  };
  run.end = () => {
    if (run.closed) return;
    run.closed = true;
    run.controller.close();
  };
  run.fail = (error) => {
    if (run.closed) return;
    run.closed = true;
    run.controller.error(error);
  };
  return run;
}

function frame(event) {
  return `data: ${JSON.stringify(event)}\n\n`;
}

// The AG-UI events the handler and provider read.
const ev = {
  started: () => ({ type: "RUN_STARTED", threadId: "thread", runId: "run" }),
  text: (delta) => ({ type: "TEXT_MESSAGE_CONTENT", messageId: "message-1", delta }),
  toolStart: (toolCallId, toolCallName) => ({ type: "TOOL_CALL_START", toolCallId, toolCallName }),
  toolArgs: (toolCallId, delta) => ({ type: "TOOL_CALL_ARGS", toolCallId, delta }),
  toolEnd: (toolCallId) => ({ type: "TOOL_CALL_END", toolCallId }),
  toolResult: (toolCallId, content) => ({ type: "TOOL_CALL_RESULT", messageId: "result-1", toolCallId, content }),
  runError: (message) => ({ type: "RUN_ERROR", message }),
  finished: () => ({ type: "RUN_FINISHED", threadId: "thread", runId: "run" }),
};

// A reply that streams the events and then ends normally.
function reply(...events) {
  return sseRun([ev.started(), ...events, ev.finished()]);
}

// A reply whose body is a plain status (no stream).
function httpReply(status, body = "") {
  return { status, body };
}

// A reply that cannot be reached: the fetch itself fails, as it does when nothing listens on the address.
function unreachable(message = "fetch failed") {
  return { unreachable: new TypeError(message) };
}

const ROUTES = [
  [
    "POST",
    /^\/$/,
    (request, match, signal) => {
      const run = chatRuns.shift();
      if (!run) {
        throw failUnexpected(`chat request with no scripted reply: POST ${BACKEND}/`);
      }
      if (run.unreachable) throw run.unreachable;
      if (run.status !== undefined) return new Response(run.body ?? "", { status: run.status });
      if (signal) signal.addEventListener("abort", () => run.fail(abortError()), { once: true });
      return new Response(run.stream, { status: 200, headers: { "content-type": "text/event-stream" } });
    },
  ],
  ["GET", /^\/api\/approvals$/, () => jsonResponse(state.approvals)],
  [
    "POST",
    /^\/api\/approvals\/([^/]+)\/(approve|reject)$/,
    (request, [, id, verb]) => {
      decisions.push({ id, decision: verb });
      const status = state.decisionStatus[id] ?? 200;
      return new Response("", { status });
    },
  ],
  ["GET", /^\/api\/fleet-tools$/, () => jsonResponse({ tools: state.fleetTools })],
  [
    "GET",
    /^\/api\/sessions$/,
    () => {
      if (state.sessionsUnreachable) throw new TypeError("fetch failed");
      return jsonResponse(state.sessionList);
    },
  ],
  [
    "GET",
    /^\/api\/sessions\/([^/]+)$/,
    (request, [, id]) => {
      if (!state.transcripts.has(id)) return new Response("not found", { status: 404 });
      return jsonResponse({ id, messages: state.transcripts.get(id) });
    },
  ],
  [
    "PUT",
    /^\/api\/sessions\/([^/]+)$/,
    (request, [, id]) => {
      saves.push({ id, body: request.body });
      return jsonResponse({ id, ok: true });
    },
  ],
  [
    "GET",
    /^\/api\/plans$/,
    () => {
      if (state.plansUnreachable) throw new TypeError("fetch failed");
      return jsonResponse(state.plans);
    },
  ],
  [
    "GET",
    /^\/api\/plans\/([^/]+)\/report$/,
    (request, [, id]) => {
      if (!state.reports.has(id)) return new Response("not found", { status: 404 });
      return new Response(state.reports.get(id), { status: 200, headers: { "content-type": "text/markdown" } });
    },
  ],
];

function failUnexpected(message) {
  unexpected.push(message);
  return new TypeError(`unexpected request in a test: ${message}`);
}

async function fakeFetch(input, init = {}) {
  const method = String(init.method || "GET").toUpperCase();
  const url = new URL(typeof input === "string" ? input : input.url);
  requests.push({ method, url: url.href, body: parseBody(init.body), headers: init.headers, signal: init.signal });
  if (init.signal?.aborted) throw abortError();
  if (url.origin !== BACKEND) throw failUnexpected(`${method} ${url.href}`);
  for (const [routeMethod, pattern, respond] of ROUTES) {
    if (routeMethod !== method) continue;
    const match = pattern.exec(url.pathname);
    if (match) return respond(requests[requests.length - 1], match, init.signal);
  }
  throw failUnexpected(`${method} ${url.href}`);
}

// Requests to the chat endpoint only (POST <backend>/), in the order sent.
function chatPosts() {
  return requests.filter((request) => request.method === "POST" && request.url === `${BACKEND}/`);
}

// The body of the Nth chat request the handler sent.
const sentBody = (index) => chatPosts()[index].body;

// Lets the pending promise callbacks and the watch loops run one round, without waiting for real time.
const flush = () => new Promise((resolve) => setImmediate(resolve));

function approvalPolls() {
  return requests.filter((request) => request.method === "GET" && request.url === `${BACKEND}/api/approvals`);
}

function resetState() {
  state.config = { agentFleet: { backendUrl: BACKEND, readWholeChat: false } };
  state.workspaceFolders = undefined;
  state.files = new Map();
  state.clipboard = "";
  state.wholeChatText = null;
  state.documentText = "";
  state.activeTextEditor = undefined;
  state.tools = [];
  state.toolCalls = [];
  state.invokeTool = () => {
    throw failUnexpected("a tool was run that the test did not script");
  };
  state.answerWarning = () => undefined;
  state.warnings = [];
  state.quickPick = () => undefined;
  state.quickPickLog = [];
  state.infos = [];
  state.errors = [];
  state.progressReports = [];
  state.commands = new Map();
  state.commandLog = [];
  state.statusItems = [];
  state.approvals = [];
  state.decisionStatus = {};
  state.fleetTools = [];
  state.sessionList = [];
  state.sessionsUnreachable = false;
  state.transcripts = new Map();
  state.plans = [];
  state.plansUnreachable = false;
  state.reports = new Map();
}

function resetRecords() {
  requests.length = 0;
  unexpected.length = 0;
  chatRuns.length = 0;
  decisions.length = 0;
  saves.length = 0;
}

// Waits for a condition that the extension reaches on its own (a fire-and-forget approval decision, a save).
async function waitFor(check, description, timeoutMs = 2000) {
  const started = Date.now();
  while (!check()) {
    if (Date.now() - started > timeoutMs) throw new Error(`timed out waiting for ${description}`);
    await new Promise((resolve) => setTimeout(resolve, 5));
  }
}

// What a chat turn writes into the response: its markdown, progress lines and buttons, in order.
function recordingStream() {
  const parts = [];
  return {
    parts,
    markdown: (value) => parts.push({ kind: "markdown", value }),
    progress: (value) => parts.push({ kind: "progress", value }),
    button: (value) => parts.push({ kind: "button", value }),
    markdownText: () =>
      parts
        .filter((part) => part.kind === "markdown")
        .map((part) => part.value)
        .join(""),
    progressTexts: () => parts.filter((part) => part.kind === "progress").map((part) => part.value),
    buttons: () => parts.filter((part) => part.kind === "button").map((part) => part.value),
  };
}

// A short helper to install the fake fetch and the per-test resets. Call once at the top of a runtime test file.
function installHarness() {
  const realFetch = globalThis.fetch;
  beforeEach(() => {
    resetState();
    resetRecords();
    globalThis.fetch = fakeFetch;
  });
  afterEach(() => {
    globalThis.fetch = realFetch;
    assert.deepEqual(unexpected, [], "the code under test asked for a URL the test did not script");
  });
}

// The compiled modules register commands and status items as soon as they are used, so the state must exist at load.
resetState();

module.exports = {
  BACKEND,
  state,
  resetState,
  fakeFetch,
  vscode,
  requests,
  unexpected,
  chatRuns,
  decisions,
  saves,
  ev,
  sseRun,
  reply,
  httpReply,
  unreachable,
  makeToken,
  recordingStream,
  chatPosts,
  sentBody,
  approvalPolls,
  waitFor,
  flush,
  frame,
  jsonResponse,
  installHarness,
  Uri,
};
