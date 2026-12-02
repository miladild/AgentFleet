// The fleet backend's records that the extension reads, as they arrive on the wire. Types only. guards.ts checks each row
// against these, and test/wireContract.test.js compares the fields with the web copies of the same records.

/** The statuses a plan can have, as the backend writes them (Planning/Domain/PlanStatus.cs). */
export type PlanStatus = "awaiting-approval" | "approved" | "running" | "blocked" | "done" | "rejected";

/** A plan's row in the plan list (Planning/Domain/PlanSummary.cs). */
export type PlanSummaryWire = {
  id: string;
  title: string;
  status: PlanStatus;
  stepsDone: number;
  stepsTotal: number;
  /** Steps that are stuck and set aside while the rest of the plan goes on (absent from an older backend). */
  stepsParked?: number;
  updatedUtc: string;
};

/** A saved conversation in the sessions list (Context/SessionRecords.cs). */
export type SessionSummary = {
  id: string;
  title: string;
  updatedAtUtc: string;
  messageCount: number;
};

/** A chat tool call that waits for the user's answer, as GET /api/approvals lists it (Api/ChatApprovals.cs). */
export type PendingApproval = {
  id: string;
  /** The chat the call belongs to; empty when the backend could not tie the call to a chat. */
  contextId: string;
  tool: string;
  /** The arguments as JSON text, already cut by the backend; empty when the list leaves them out. */
  arguments: string;
  /** Whole seconds until the backend refuses the call. */
  secondsLeft: number;
};
