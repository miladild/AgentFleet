// A chat tool call that waits for the user's answer, as the approvals list shows it. Mirrors the pending record in
// Api/ChatApprovals.cs; secondsLeft is the time left before the call is refused.

/** A chat tool call that waits for the user's answer, as GET /api/approvals lists it (Api/ChatApprovals.cs). */
export type PendingApproval = {
  id: string;
  contextId: string;
  tool: string;
  arguments: string;
  requestedAtUtc: string;
  expiresAtUtc: string;
  secondsLeft: number;
};
