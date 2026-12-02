// Run with: npm test (compiles first). The checks on backend rows that may arrive malformed.
const test = require("node:test");
const assert = require("node:assert/strict");
const { isFleetMcpToolRow, isObject, isPlanSummary, isSessionSummary } = require("../out/guards.js");

const plan = {
  id: "0123456789abcdef0123456789abcdef",
  title: "Add the helper",
  status: "running",
  stepsDone: 1,
  stepsTotal: 3,
  updatedUtc: "2026-12-02T08:00:00Z",
};

const session = {
  id: "11111111-2222-3333-4444-555555555555",
  title: "A chat",
  createdAtUtc: "2026-12-01T08:00:00Z",
  updatedAtUtc: "2026-12-02T08:00:00Z",
  messageCount: 4,
};

test("isObject accepts objects and arrays, and refuses null and scalars", () => {
  assert.equal(isObject({}), true);
  assert.equal(isObject([]), true);
  for (const value of [null, undefined, "text", 7, true]) assert.equal(isObject(value), false);
});

test("isPlanSummary keeps a complete plan row, with or without stepsParked", () => {
  assert.equal(isPlanSummary(plan), true);
  assert.equal(isPlanSummary({ ...plan, stepsParked: 0 }), true);
});

test("isPlanSummary refuses a row with a missing or mistyped field, or an unknown status", () => {
  assert.equal(isPlanSummary({ ...plan, id: 5 }), false);
  assert.equal(isPlanSummary({ ...plan, stepsDone: "1" }), false);
  assert.equal(isPlanSummary({ ...plan, stepsParked: "2" }), false);
  assert.equal(isPlanSummary({ ...plan, status: "paused" }), false);
  const { updatedUtc, ...withoutTime } = plan;
  assert.equal(isPlanSummary(withoutTime), false);
  assert.equal(isPlanSummary(null), false);
});

test("isSessionSummary keeps a complete chat row and refuses a broken one", () => {
  assert.equal(isSessionSummary(session), true);
  assert.equal(isSessionSummary({ ...session, messageCount: "4" }), false);
  assert.equal(isSessionSummary({ ...session, title: undefined }), false);
  assert.equal(isSessionSummary([]), false);
});

test("isFleetMcpToolRow keeps a tool with a name, description and input schema object", () => {
  const tool = { source: "fleet", description: "Lists files", inputSchema: { type: "object" } };
  assert.equal(isFleetMcpToolRow(tool), true);
  assert.equal(isFleetMcpToolRow({ ...tool, inputSchema: null }), false);
  assert.equal(isFleetMcpToolRow({ ...tool, inputSchema: "object" }), false);
  assert.equal(isFleetMcpToolRow({ ...tool, description: 3 }), false);
});
