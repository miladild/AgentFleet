/** The model lab's answers from the backend, as the web UI reads them (see agent/Api/ModelLabEndpoints.cs). */

/** A text machine and the model it is set to serve. */
export type ModelLabMachine = { node: string; model: string };

/** The kinds of setting: a decimal, a whole number, the system prompt text, or a list of text entries. */
export type ModelLabSettingKind = "number" | "integer" | "text" | "list";

/** One setting in the lab's table: whether plan runs pick it up, and the plain reason. */
export type ModelLabSettingView = {
  name: string;
  kind: ModelLabSettingKind;
  affectsPlanRuns: boolean;
  note: string;
};

/** An installed model: its system prompt and parameters as Ollama holds them, its capabilities, and the settings table. */
export type ModelLabBase = {
  node: string;
  model: string;
  system: string | null;
  parameters: Record<string, unknown>;
  capabilities: string[];
  settings: ModelLabSettingView[];
};

/** A settings variant the lab made from an installed model. */
export type ModelLabVariant = {
  id: string;
  name: string;
  node: string;
  baseModel: string;
  kind: string;
  parameters: Record<string, unknown>;
  system: string | null;
  createdUtc: string;
  toolsSupported: boolean;
};

/** The body of a request to create a variant. Only the settings the user changed are in `parameters`. */
export type ModelLabVariantRequest = {
  node: string;
  baseModel: string;
  name: string;
  parameters?: Record<string, unknown>;
  system?: string;
};

/** The lab's source folder: the Fleet source checkout that holds scripts/ and bench/. Null until it is set. */
export type ModelLabSourceSettings = { sourceDir: string | null };

/** One task's results on one side: runs, runs that passed the hidden tests, plan status, attempts, minutes and why runs failed. */
export type ModelLabTaskResult = {
  task: string;
  runs: number;
  passedHidden: number;
  planStatus: string;
  attempts: number;
  minutes: number;
  failureClass: string;
};

/** One side of a comparison: its model, each task's results, the totals, and how many rows the import stored or skipped as repeats. */
export type ModelLabSide = {
  model: string;
  tasks: ModelLabTaskResult[];
  totals: { runs: number; passedHidden: number; minutes: number };
  imported: number;
  duplicates: number;
};

/** The states a comparison can be in. */
export type ModelLabComparisonStatus = "running" | "done" | "failed" | "cancelled" | "interrupted";

/** A baseline and a candidate run on the same tasks. Side and completedRuns are set while it runs. */
export type ModelLabComparison = {
  id: string;
  node: string;
  baseline: string;
  candidate: string;
  tasks: string[];
  repeat: number;
  status: ModelLabComparisonStatus;
  startedUtc: string;
  finishedUtc: string | null;
  error: string | null;
  side: "baseline" | "candidate" | null;
  completedRuns: number;
  runsPerSide: number;
  baselineResult: ModelLabSide | null;
  candidateResult: ModelLabSide | null;
  outputTail: string[];
};

/** The body of a request to start a comparison. */
export type ModelLabComparisonRequest = {
  node: string;
  baseline: string;
  candidate: string;
  tasks: string[];
  repeat: number;
};

/** One message of a training example: a role of system, user, assistant or tool, and its text. */
export type DatasetMessage = { role: "system" | "user" | "assistant" | "tool"; content: string };

/** One example in a preview. Source is "file" for a line of the uploaded file, or "chat" for a saved chat. Flags holds "secret" when the text looks like a key, token or password. */
export type DatasetExample = {
  index: number;
  source: "file" | "chat";
  chatTitle: string | null;
  messages: DatasetMessage[];
  flags: string[];
};

/** A problem with one line of the file (line is its number) or with one picked chat (line is null). */
export type DatasetLineError = { line: number | null; message: string };

/** What a preview found in the input. Nothing is saved by a preview. */
export type DatasetPreview = { examples: DatasetExample[]; errors: DatasetLineError[] };

/** A saved dataset. */
export type ModelLabDataset = { id: string; name: string; examples: number; createdUtc: string };

/** The body of a preview: the file text (or null) and the saved chats picked. */
export type DatasetPreviewRequest = { jsonl: string | null; chatIds: string[] };

/** The body of a save: the same input as the preview, plus the examples removed and the flagged examples to include, by index. */
export type DatasetCreateRequest = DatasetPreviewRequest & {
  name: string;
  excluded: number[];
  includeFlagged: number[];
};
