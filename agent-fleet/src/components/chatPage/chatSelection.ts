/**
 * Which chat the user wants on screen while requests for chats are still on their way. Opening, deleting and resuming
 * all answer late, so each asks here whether its answer is still wanted before it touches the chat.
 */
export function createChatSelection() {
  let opening: string | null = null;
  // Counts what the user did to the chat, so a resume that started earlier can tell it has been overtaken.
  let generation = 0;
  const deleted = new Set<string>();

  return {
    /** The chat that was picked and is not on screen yet. */
    get opening() {
      return opening;
    },
    /** A saved chat was picked; `null` stands for a new, blank one. */
    pick(id: string | null) {
      generation++;
      opening = id;
    },
    /** A picked chat has arrived, or could not be read. True when it is still the one wanted. */
    settle(id: string) {
      if (opening !== id) return false;
      opening = null;
      return true;
    },
    /** A chat was deleted. True when it was still being opened; that open is given up. */
    remove(id: string) {
      deleted.add(id);
      if (opening !== id) return false;
      generation++;
      opening = null;
      return true;
    },
    /** The delete was undone. */
    restore(id: string) {
      deleted.delete(id);
    },
    /**
     * Starts resuming the chat that was open last. The returned check is true while nothing has overtaken it: no chat
     * picked or started, and this one not deleted.
     */
    resume(id: string) {
      const started = generation;
      return () => generation === started && opening === null && !deleted.has(id);
    },
  };
}

export type ChatSelection = ReturnType<typeof createChatSelection>;
