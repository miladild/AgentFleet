// The text of a fleet chat: the saved transcript merged with this workspace's instructions, a one-line description for
// the picker, the chat's own earlier turns, and whether a message asks to run a plan. Kept free of the vscode module.

/** A message as the backend stores and replays it (AG-UI shape); the web UI's may carry more fields. */
export interface WireMessage {
  id: string;
  role: string;
  content?: unknown;
  toolCallId?: string;
}

/** Opening words of the workspace instructions message, so that message can be told apart from the chat's own messages. */
export const INSTRUCTIONS_PREFIX = "Workspace custom instructions";

function isInstructions(message: WireMessage): boolean {
  return message.role === "system" && typeof message.content === "string" && message.content.startsWith(INSTRUCTIONS_PREFIX);
}

/**
 * The messages for one turn of an @fleet chat that continues a fleet conversation: the conversation's saved
 * transcript (so turns made in the web UI are included and kept), this workspace's instructions sent fresh
 * instead of an old copy, then the new user message. Null when the transcript is not a list.
 */
export function continuedMessages(transcript: unknown, instructions: WireMessage | null, turn: WireMessage): WireMessage[] | null {
  if (!Array.isArray(transcript)) {
    return null;
  }

  const saved = transcript.filter(
    (message): message is WireMessage =>
      typeof message === "object" && message !== null && typeof (message as WireMessage).role === "string" && !isInstructions(message as WireMessage),
  );
  return [...(instructions ? [instructions] : []), ...saved, turn];
}

/** A one-line description of a chat for a picker: how many messages and how long ago it was used. */
export function describeSession(messageCount: number, updatedAtUtc: string, now: Date = new Date()): string {
  const minutes = Math.max(0, Math.round((now.getTime() - new Date(updatedAtUtc).getTime()) / 60000));
  const ago =
    minutes < 1 ? "just now" : minutes < 60 ? `${minutes} min ago` : minutes < 48 * 60 ? `${Math.round(minutes / 60)} h ago` : `${Math.round(minutes / 1440)} days ago`;
  return `${messageCount} message${messageCount === 1 ? "" : "s"}, ${ago}`;
}

const MAX_OTHER_TURNS_CHARS = 16000;
const MIN_OTHER_TURNS_CHARS = 200;

/**
 * What the rest of the chat said, from the chat view's "Copy All" text. VS Code gives a chat participant only its own
 * earlier turns, so a plan worked out with GitHub Copilot earlier in the same chat would never reach the fleet. The
 * current request (and anything after it) is cut off and the fleet's own earlier prompts and answers are taken out.
 * Null when nothing of substance is left. A long chat keeps its end, where the plan usually is.
 */
export function otherChatTurns(transcript: string, prompt: string, fleetTurns: readonly string[]): string | null {
  let text = transcript.replace(/\r\n/g, "\n");
  // The current request is the last one, typed as "@fleet ..." (a bare "@fleet /plan" has no prompt of its own).
  const current = prompt.replace(/\r\n/g, "\n").trim() || "@fleet";
  const at = text.lastIndexOf(current);
  if (at >= 0) {
    const lineStart = text.lastIndexOf("\n", at);
    text = lineStart >= 0 ? text.slice(0, lineStart) : "";
  }

  for (const turn of fleetTurns) {
    const known = turn.replace(/\r\n/g, "\n").trim();
    if (known.length >= 20) text = text.split(known).join("");
  }

  text = text.replace(/\n{3,}/g, "\n\n").trim();
  if (text.replace(/\s+/g, "").length < MIN_OTHER_TURNS_CHARS) return null;
  return text.length <= MAX_OTHER_TURNS_CHARS ? text : `(the start of the chat is cut)\n${text.slice(-MAX_OTHER_TURNS_CHARS)}`;
}

/** Whether a message hands a plan over to be carried out: "run the plan above", "dispatch this plan overnight". */
export function asksToRunPlan(prompt: string): boolean {
  return (
    /\bplan\b/i.test(prompt) &&
    /\b(run|execute|implement|carry|dispatch|start|kick|build|split|spread|distribute|assign|hand|send|go ahead|work on|overnight|tonight|do (it|this|that|the))\b/i.test(
      prompt,
    )
  );
}
