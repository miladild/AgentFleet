import assert from "node:assert/strict";
import { test } from "node:test";
import { deletedMessage, deriveTitle, filterSessions, isStaleSession, relativeTime, upsertSession, withoutPending } from "./sessionModel.ts";

const session = (id, title, updatedAtUtc = "2026-10-05T00:00:00Z") => ({
  id,
  title,
  createdAtUtc: updatedAtUtc,
  updatedAtUtc,
  messageCount: 2,
});

test("the title comes from the first user message, collapsed to one line", () => {
  assert.equal(deriveTitle([{ role: "assistant", content: "hi" }, { role: "user", content: "  Fix\n the   build " }]), "Fix the build");
  assert.equal(deriveTitle([{ role: "user", content: [{ type: "text", text: "From parts" }] }]), "From parts");
});

test("a missing or blank first message is titled Untitled", () => {
  assert.equal(deriveTitle([]), "Untitled");
  assert.equal(deriveTitle([{ role: "user", content: "   " }]), "Untitled");
});

test("a long title is cut to 42 characters with an ellipsis", () => {
  const title = deriveTitle([{ role: "user", content: "a".repeat(60) }]);
  assert.equal(title, `${"a".repeat(42)}…`);
});

test("relative time counts minutes, hours and days", () => {
  const now = Date.parse("2026-10-05T12:00:00Z");
  assert.equal(relativeTime("2026-10-05T11:59:30Z", now), "now");
  assert.equal(relativeTime("2026-10-05T11:30:00Z", now), "30m");
  assert.equal(relativeTime("2026-10-05T06:00:00Z", now), "6h");
  assert.equal(relativeTime("2026-10-01T12:00:00Z", now), "4d");
});

test("a conversation used more than twelve hours ago is stale", () => {
  const now = Date.parse("2026-10-05T12:00:00Z");
  assert.equal(isStaleSession("2026-10-04T01:00:00Z", now), true);
  assert.equal(isStaleSession("2026-10-05T11:00:00Z", now), false);
  assert.equal(isStaleSession(undefined, now), false);
});

test("the search matches titles without regard to case and ignores surrounding spaces", () => {
  const sessions = [session("a", "Deploy plan"), session("b", "Lint rules")];
  assert.deepEqual(filterSessions(sessions, "  DEPLOY "), [sessions[0]]);
  assert.equal(filterSessions(sessions, "   "), sessions);
});

test("a saved session replaces its older entry and moves to the top", () => {
  const older = session("a", "Old", "2026-10-01T00:00:00Z");
  const other = session("b", "Other", "2026-10-02T00:00:00Z");
  const saved = session("a", "New", "2026-10-03T00:00:00Z");
  assert.deepEqual(upsertSession([older, other], saved).map((s) => s.id), ["a", "b"]);
  assert.equal(upsertSession([older, other], saved)[0].title, "New");
});

test("sessions waiting in the Undo window are left out of the list", () => {
  const sessions = [session("a", "One"), session("b", "Two")];
  assert.deepEqual(withoutPending(sessions, ["a"]), [sessions[1]]);
  assert.equal(withoutPending(sessions, []), sessions);
});

test("the delete message cuts a long title and keeps a short one whole", () => {
  assert.equal(deletedMessage("Fix the build"), 'Deleted "Fix the build".');
  assert.equal(deletedMessage("a".repeat(40)), `Deleted "${"a".repeat(32)}…".`);
});
