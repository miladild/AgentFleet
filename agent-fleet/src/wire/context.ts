/** One event from a chat's record, such as a message, decision, tool call, route, verification or error, with its payload and whether it is pinned. */
export type ContextEvent = {
  id: number;
  taskId: string | null;
  kind: string;
  actor: string | null;
  node: string | null;
  atUtc: string;
  payload: Record<string, unknown> & { message?: { content?: unknown }; role?: string };
  pinned: boolean;
};

/** A file that earlier work recorded, with the hash it had then and whether it still matches the file on disk. */
export type Artifact = {
  id: string;
  path: string;
  version: number;
  sha256: string | null;
  exists: boolean;
  matchesRecordedHash: boolean;
};

export type Handoff = {
  id: string;
  createdAtUtc: string;
  envelope: {
    fromAgent: string | null;
    toAgent: string | null;
    goal: string;
    currentTask: string;
    nextAction: string;
    completionCondition: string;
    completedWork: string[];
    verificationEvidence: string[];
  };
};

/** The full context of one chat or plan as the server returns it for the Context panel. */
export type Inspection = {
  context: { id: string; title: string; eventCount: number; messageCount: number; updatedAtUtc: string };
  recentEvents: ContextEvent[];
  handoffs: Handoff[];
  artifacts: Artifact[];
  latestCheckpoint: { kind: string; sequence: number; createdAtUtc: string } | null;
  latestSummary: { version: number; text: string; startSequence: number; endSequence: number } | null;
  preview: { text: string; eventIds: number[]; artifactIds: string[]; wasTruncated: boolean };
  pinned?: ContextEvent[] | null;
};

/** One payload sent to an agent, kept so the panel can show exactly what that agent received. */
export type Delivery = { id: number; node: string | null; atUtc: string; payload: { text?: string; eventIds?: number[]; taskId?: string | null; supplemental?: boolean } };

/** Sizes and counts of the saved chat history, shown in the Config panel. The oldest activity time is null when nothing is recorded. */
export type HistoryStorage = { bytes: number; contexts: number; chats: number; events: number; oldestActivityUtc: string | null };

export type CleanupItem = { id: string; title: string; lastActivityUtc: string; messageCount: number };

/** What a history cleanup deletes, or would delete when it is a dry run. The preview and the real run share this shape so the panel shows both the same way. */
export type CleanupResult = {
  dryRun: boolean;
  olderThanDays: number | null;
  chats: CleanupItem[];
  keptForPlans: number;
  deliveriesTrimmed: number;
  bytesBefore: number;
  bytesAfter: number;
};

/** The history summary the Config panel loads: current storage, the auto-delete and copy settings, and a dry-run preview of the next cleanup. */
export type HistoryStorageResponse = {
  storage: HistoryStorage;
  deleteAfterDays: number;
  keepDeliveriesPerChat: number;
  preview: CleanupResult;
};

/** One event of the durable record, as the backend returns it. */
export type RecordEvent = {
  id: number;
  taskId: string | null;
  kind: string;
  node: string | null;
  atUtc: string;
  payload: Record<string, unknown> | null;
};

/** A conversation's context row: its id, its title and when it last changed. */
export type ContextSummary = { id: string; title: string; updatedAtUtc: string };
