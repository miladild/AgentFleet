/** Whether this page was opened from another computer rather than from this one. */
export function isViewedRemotely(): boolean {
  return typeof window !== "undefined" && !["localhost", "127.0.0.1", "[::1]"].includes(window.location.hostname);
}
