// Run with: npm test (compiles first). The @fleet chat's plan proposals, its /status and /plan commands, and running
// a plan from the chat. The chat handler runs against the stub of the vscode module (see test/support/vscodeHarness.js).

const test = require("node:test");
const assert = require("node:assert/strict");
const harness = require("./support/vscodeHarness.js");
const { BACKEND, state, requests, chatRuns, ev, reply, chatPosts, sentBody } = harness;
const { CONTEXT, PLAN_ID, userTurn, fleetTurn, chat, distinctRequests, useChatContinuation } = require("./support/chatHandler.js");

harness.installHarness();
useChatContinuation(test);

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
