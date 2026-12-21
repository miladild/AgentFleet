type ChatMessageLike = { id: string; content?: unknown };
type Rating = "up" | "down";

export type FeedbackSlot = {
  onThumbsUp: (message: ChatMessageLike) => void;
  onThumbsDown: (message: ChatMessageLike) => void;
};

/** The longest part of a reply kept with a rating. */
const EXCERPT_LENGTH = 300;

/**
 * The thumbs handlers of the assistant messages, made once. The chat library redraws every assistant message when the
 * object it is given changes, so a new object on each streamed token would draw (and parse the markdown of) every
 * earlier reply again. `currentThreadId` is read when a thumb is pressed, so the one object stays right when the chat
 * moves to another conversation.
 */
export function createFeedbackSlot(
  currentThreadId: () => string | null | undefined,
  send: (threadId: string, body: { rating: Rating; messageId: string; excerpt: string }) => void,
): FeedbackSlot {
  function feedback(rating: Rating, message: ChatMessageLike) {
    const threadId = currentThreadId();
    if (!threadId) return;
    const excerpt = typeof message.content === "string" ? message.content.slice(0, EXCERPT_LENGTH) : "";
    send(threadId, { rating, messageId: message.id, excerpt });
  }
  return { onThumbsUp: (message) => feedback("up", message), onThumbsDown: (message) => feedback("down", message) };
}
