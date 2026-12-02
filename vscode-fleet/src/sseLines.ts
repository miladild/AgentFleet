// Reads a server-sent-event stream one line at a time. The fleet's reply is read in two places (the language model
// reply and the chat round), and both use this loop. They differ only in two choices, given as options: whether a last
// line with no newline is still handed over, and whether each line loses its trailing whitespace first.

/** The part of a cancellation token that the reader needs. */
export interface CancellationLike {
  readonly isCancellationRequested: boolean;
}

/** How a caller wants the lines of its stream handled. */
export interface SseLineOptions {
  /** When true, a last line with no newline is handed over when the stream ends. When false it is dropped. */
  flushTrailing: boolean;
  /** When true, trailing whitespace (including a carriage return) is removed from each line before it is handed over. */
  trimEnd: boolean;
}

/** How a read ends: the stream ended, the request was cancelled, or the caller asked to stop. */
export type SseLinesResult = "done" | "cancelled" | "stopped";

/**
 * Reads the stream and hands each line to onLine until the stream ends. The reader is released however the read ends.
 * A cancelled request cancels the stream and returns "cancelled"; a line that onLine answers "stop" ends the read at once
 * with "stopped", and the rest of the stream is not read.
 */
export async function readSseLines(
  body: ReadableStream<Uint8Array>,
  token: CancellationLike,
  onLine: (line: string) => "continue" | "stop",
  opts: SseLineOptions,
): Promise<SseLinesResult> {
  const reader = body.getReader();
  const decoder = new TextDecoder();
  const handle = (raw: string) => onLine(opts.trimEnd ? raw.trimEnd() : raw);
  let buffer = "";
  try {
    while (true) {
      if (token.isCancellationRequested) {
        await reader.cancel();
        return "cancelled";
      }
      const { done, value } = await reader.read();
      if (done) break;
      buffer += decoder.decode(value, { stream: true });
      const lines = buffer.split("\n");
      buffer = lines.pop() ?? "";
      for (const line of lines) {
        if (handle(line) === "stop") return "stopped";
      }
    }
    if (opts.flushTrailing) {
      buffer += decoder.decode();
      if (buffer && handle(buffer) === "stop") return "stopped";
    }
    return "done";
  } finally {
    reader.releaseLock();
  }
}
