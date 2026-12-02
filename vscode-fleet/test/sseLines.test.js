// Run with: npm test (compiles first). Covers the shared server-sent-event line reader without VS Code.
const test = require("node:test");
const assert = require("node:assert/strict");
const { readSseLines } = require("../out/sseLines.js");

const encoder = new TextEncoder();

// A stream that yields each chunk as its own read, so lines can be split across reads.
function streamOf(chunks) {
  let index = 0;
  return new ReadableStream({
    pull(controller) {
      if (index < chunks.length) controller.enqueue(encoder.encode(chunks[index++]));
      else controller.close();
    },
  });
}

const NEVER_CANCELLED = { isCancellationRequested: false };

test("lines split across reads are handed over whole, and a trailing line is kept only when asked", async () => {
  const seen = [];
  const onLine = (line) => {
    seen.push(line);
    return "continue";
  };

  const kept = await readSseLines(streamOf(["data: a\r\nda", "ta: b\n", "data: tail"]), NEVER_CANCELLED, onLine, {
    flushTrailing: true,
    trimEnd: true,
  });
  assert.equal(kept, "done");
  assert.deepEqual(seen, ["data: a", "data: b", "data: tail"]);

  seen.length = 0;
  const dropped = await readSseLines(streamOf(["data: a\n", "data: tail"]), NEVER_CANCELLED, onLine, {
    flushTrailing: false,
    trimEnd: false,
  });
  assert.equal(dropped, "done");
  assert.deepEqual(seen, ["data: a"]);
});

test("without trimEnd each line keeps its carriage return", async () => {
  const seen = [];
  await readSseLines(streamOf(["data: a\r\n"]), NEVER_CANCELLED, (line) => (seen.push(line), "continue"), {
    flushTrailing: false,
    trimEnd: false,
  });
  assert.deepEqual(seen, ["data: a\r"]);
});

test("a stop answer ends the read at once and the rest of the stream is not handed over", async () => {
  const seen = [];
  const result = await readSseLines(streamOf(["one\ntwo\nthree\n"]), NEVER_CANCELLED, (line) => {
    seen.push(line);
    return line === "two" ? "stop" : "continue";
  }, { flushTrailing: true, trimEnd: false });
  assert.equal(result, "stopped");
  assert.deepEqual(seen, ["one", "two"]);
});

test("a cancelled request returns cancelled before reading and hands over no lines", async () => {
  const seen = [];
  const result = await readSseLines(streamOf(["one\n"]), { isCancellationRequested: true }, (line) => {
    seen.push(line);
    return "continue";
  }, { flushTrailing: true, trimEnd: true });
  assert.equal(result, "cancelled");
  assert.deepEqual(seen, []);
});
