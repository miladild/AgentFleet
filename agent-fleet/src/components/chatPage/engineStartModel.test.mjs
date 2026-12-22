import assert from "node:assert/strict";
import { test } from "node:test";
import { engineStartPath, offersEngineStart, showsNote, START_ENGINE_LABEL, startAnswerNote, STARTING_ENGINE_TEXT } from "./engineStartModel.ts";

const down = (cause) => ({ cause, detail: "d", sinceUtc: "t", lastAttemptUtc: "t", lastAttempt: "a" });

test("the button is offered for a machine the backend can start when nothing listens at its address", () => {
  assert.equal(offersEngineStart({ canStartEngine: true, diagnosis: down("port_closed") }), true);
});

test("the button is not offered for a machine that is up, or whose backend cannot start it", () => {
  assert.equal(offersEngineStart({ canStartEngine: true, diagnosis: null }), false);
  assert.equal(offersEngineStart({ canStartEngine: true }), false);
  assert.equal(offersEngineStart({ canStartEngine: false, diagnosis: down("port_closed") }), false);
  assert.equal(offersEngineStart({ diagnosis: down("port_closed") }), false);
});

test("the button is not offered when the machine is down for a reason a start would not fix", () => {
  for (const cause of ["name_not_resolved", "host_unreachable", "port_blocked", "server_not_answering", "model_missing", "authentication"]) {
    assert.equal(offersEngineStart({ canStartEngine: true, diagnosis: down(cause) }), false, cause);
  }
});

test("the request path holds the machine's name, encoded, and nothing else", () => {
  assert.equal(engineStartPath("fast"), "/api/machines/fast/engine");
  assert.equal(engineStartPath("a/b?c=d"), "/api/machines/a%2Fb%3Fc%3Dd/engine");
});

test("the button and the waiting text say which engine is started", () => {
  assert.equal(START_ENGINE_LABEL, "Start Junie Local");
  assert.match(STARTING_ENGINE_TEXT, /^Starting Junie Local\./);
});

test("a start that worked shows the backend's sentence as a note that is not an error", () => {
  const note = startAnswerNote(200, { started: true, message: 'Started Junie Local for machine "fast": it answers and lists its model.' });
  assert.deepEqual(note, { text: 'Started Junie Local for machine "fast": it answers and lists its model.', error: false });
});

test("a refused or failed start shows the backend's own sentence as an error", () => {
  assert.deepEqual(startAnswerNote(409, { error: 'Did not start Junie Local for machine "fast": it already answers.' }), {
    text: 'Did not start Junie Local for machine "fast": it already answers.',
    error: true,
  });
  assert.deepEqual(startAnswerNote(502, { error: "Could not reach the backend. Is it running?" }), {
    text: "Could not reach the backend. Is it running?",
    error: true,
  });
});

test("an answer in another shape gets a plain sentence with the status", () => {
  assert.deepEqual(startAnswerNote(500, null), { text: "Could not start Junie Local (HTTP 500).", error: true });
  assert.deepEqual(startAnswerNote(404, "Not found"), { text: "Could not start Junie Local (HTTP 404).", error: true });
  assert.deepEqual(startAnswerNote(200, { started: false }), { text: "Could not start Junie Local (HTTP 200).", error: true });
  assert.deepEqual(startAnswerNote(200, { started: true }), { text: "Junie Local started.", error: false });
});

test("a long answer is cut so it cannot fill the machine's row", () => {
  const note = startAnswerNote(502, { error: "x".repeat(1000) });
  assert.equal(note.text.length, 400);
  assert.ok(note.text.endsWith("…"));
});

test("while the button is offered only a failure is shown, and otherwise only a start", () => {
  const failure = { text: "Could not start.", error: true };
  const started = { text: "Started.", error: false };
  assert.equal(showsNote(failure, true), true);
  assert.equal(showsNote(started, true), false);
  assert.equal(showsNote(started, false), true);
  assert.equal(showsNote(failure, false), false);
  assert.equal(showsNote(null, true), false);
  assert.equal(showsNote(null, false), false);
});
