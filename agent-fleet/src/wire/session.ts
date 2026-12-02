// A saved conversation as the sessions list shows it. Mirrors the summary record in Context/SessionRecords.cs.

/** A saved conversation in the sessions list (Context/SessionRecords.cs). */
export type SessionSummary = {
  id: string;
  title: string;
  createdAtUtc: string;
  updatedAtUtc: string;
  messageCount: number;
};
