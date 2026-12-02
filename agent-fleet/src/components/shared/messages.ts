/**
 * The message the browser shows when a request to the Next.js proxy fails before the backend answers.
 */
export const BACKEND_UNREACHABLE = "Could not reach the backend.";

/**
 * A status line shown under a form or action: its text, and whether it reports a failure.
 */
export type Notice = { text: string; error: boolean };
