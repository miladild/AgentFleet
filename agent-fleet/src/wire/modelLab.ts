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
  /** Seconds spent unloading the machine's models and loading this side's model; not in the task minutes. */
  warmupSeconds?: number | null;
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
  /** Progress fields the backend may add. Each one is optional: a missing or null one is not shown. */
  elapsedSeconds?: number | null;
  currentTask?: string | null;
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

/** A base model the training runner can start from: its id, the stock model it stands for, and a note for the user. */
export type ModelLabTrainingBase = {
  id: string;
  stockModel: string;
  note: string;
  /** What the estimates need to know about the model. Null for one the lab has no figures for. */
  size?: ModelLabModelSize | null;
};

/** The figures of a base model behind the estimates. */
export type ModelLabModelSize = {
  /** Billions of weights. */
  weightsB: number;
  layers: number;
  /** The width of one layer. */
  width: number;
  /** The summed widths of the parts of one layer that the learned part attaches to. */
  loraWidths: number;
  /** Bytes of conversation memory for one token of context. */
  contextBytesPerToken: number;
  /** Tokens learned from in one second: an assumption until a run was measured. */
  tokensPerSecond: number;
};

/** What this computer has for the lab. A figure that could not be read is null, never 0. The card and the memory are their stated sizes (16 for a 16 GB card). */
export type ModelLabHardware = {
  cardName: string | null;
  cardGb: number | null;
  ramGb: number | null;
  /** The smaller of the free space on the training engine's drive and on the lab folder's drive. */
  freeDiskGb: number | null;
};

/** The pinned versions a training environment is built from (the trainer's runtime.json). */
export type ModelLabTrainingRuntimePins = { unsloth: string; unslothZoo: string; llamaCppTag: string };

/** The training environment's state: missing, installing, ready or broken, its versions and the previous version kept for rollback. */
export type ModelLabTrainingRuntime = {
  state: "missing" | "installing" | "ready" | "broken";
  unslothVersion: string | null;
  unslothZooVersion: string | null;
  llamaCppTag: string | null;
  previousVersion: string | null;
  /** The versions a new environment would be built from, from the trainer's runtime.json; null when that file cannot be read. */
  defaults?: ModelLabTrainingRuntimePins | null;
};

/** Whether the training runner can run on this computer, the plain reason when it cannot, and the environment's state (absent or null when WSL did not answer). */
export type ModelLabTrainingEnvironment = { ready: boolean; problem: string | null; runtime?: ModelLabTrainingRuntime | null };

/** The base models and the environment check, as the training tab reads them. */
export type ModelLabTrainingBases = { bases: ModelLabTrainingBase[]; environment: ModelLabTrainingEnvironment; hardware?: ModelLabHardware | null };

/** The states a training job can be in. */
export type ModelLabTrainingStatus = "running" | "done" | "failed" | "stopped" | "interrupted";

/** The steps a training job goes through, in order. */
export type ModelLabTrainingStage = "starting" | "loading" | "training" | "saving" | "exporting" | "registering" | "done";

/** A model a training job made: the untrained base (baseline) or the trained one, with whether it can use tools. */
export type ModelLabTrainingModel = { kind: "baseline" | "trained"; name: string; toolsSupported: boolean };

/** A training job: its settings, where it is, its progress, and the models it has made so far. */
export type ModelLabTrainingJob = {
  id: string;
  name: string;
  baseModel: string;
  stockModel: string;
  datasetId: string;
  status: ModelLabTrainingStatus;
  stage: ModelLabTrainingStage;
  step: number;
  totalSteps: number;
  loss: number | null;
  error: string | null;
  createdUtc: string;
  finishedUtc: string | null;
  models: ModelLabTrainingModel[];
  /** Fields the backend may add. Each one is optional: a missing or null one is not shown. */
  elapsedSeconds?: number | null;
  failureTail?: string[] | null;
  logPath?: string | null;
  versions?: Record<string, string | null> | string | null;
  /** True when the untrained baseline came from the cache instead of being built again. */
  baselineCached?: boolean | null;
  /** Which of the job's runs is active, or was the last one: the untouched copy, then the training. */
  run?: ModelLabRunPosition | null;
  /** The loss at each reported step, oldest first; at most 200 points. */
  lossHistory?: ModelLabLossPoint[] | null;
  /** Examples left out because they were too long or held no answer. */
  rowsDropped?: number | null;
  /** Set when the model learned from the full text instead of from the answers only. */
  lossWarning?: string | null;
  /** The settings the job was started with. */
  settings?: ModelLabTrainingSettings | null;
  /** What to change after a failure the lab recognises. */
  suggestion?: ModelLabSuggestion | null;
  /** The names of the finished models that are not in Ollama yet; `error` says why. They can be added later. */
  notAdded?: string[] | null;
  /** Why an ended run still has the graphics card, and what to do about it. Null when it does not. */
  heldReason?: string | null;
};

export type ModelLabRunPosition = { kind: "baseline" | "trained"; number: number; count: number };
export type ModelLabLossPoint = { step: number; loss: number };

/** The compression of the finished model file. */
export type ModelLabCompression = "q4_k_m" | "q5_k_m" | "q8_0";

export type ModelLabTrainingSettings = {
  epochs: number;
  maxSteps: number;
  learningRate: number;
  maxSeqLength: number;
  loraRank: number;
  batchSize: number;
  compression: ModelLabCompression;
  includeBaseline: boolean;
};

/** A known failure: what went wrong in plain words, and the settings that would avoid it (empty when no setting does). */
export type ModelLabSuggestion = { code: "out-of-memory" | "all-too-long" | "disk-full"; text: string; changes: Partial<ModelLabTrainingSettings> };

/** One thing that must be in order before a job can start. `fix` says what to do when it is not. */
export type ModelLabReadyCheck = { id: "engine" | "name" | "ollama" | "card" | "disk" | "plan" | "lab"; ok: boolean; text: string; fix: string | null };
export type ModelLabReadiness = { ready: boolean; checks: ModelLabReadyCheck[] };

/** The length of every example of a dataset in tokens. Approximate: four characters are counted as one token. */
export type ModelLabDatasetLengths = { approximate: boolean; lengths: number[] };

/**
 * One question put to a finished job's two models, one after the other. It runs in the background and is read again until it is
 * no longer running. An answer is null until it is there, and stays null for a job without that model.
 */
export type ModelLabAsk = {
  question: string;
  status: "running" | "done" | "failed";
  baseline: ModelLabAnswer | null;
  trained: ModelLabAnswer | null;
  error: string | null;
};
export type ModelLabAnswer = { model: string; text: string; seconds: number };

/** The body of a request to start a training job. */
export type ModelLabTrainingRequest = {
  baseModel: string;
  stockModel: string;
  datasetId: string;
  name: string;
  epochs: number;
  maxSteps: number;
  learningRate: number;
  maxSeqLength: number;
  includeBaseline: boolean;
  /** Not sent: 16, 2 and q4_k_m. */
  loraRank?: number;
  batchSize?: number;
  compression?: ModelLabCompression;
};

/** Whether the lab is busy with a long job (a comparison, a training run or a plan), and the plain reason when it is. */
export type ModelLabStatus = { busy: boolean; reason: string | null };

/** The versions a training environment reports; a version that is not known is null. */
export type ModelLabRuntimeVersions = { unslothVersion: string | null; unslothZooVersion: string | null };

/** The newest releases on PyPI: unsloth, and the unsloth_zoo release it runs with. */
export type ModelLabRuntimeReleases = { unsloth: string; unslothZoo: string };

/** A check for updates: what is installed, the newest releases, and whether an update would change anything. */
export type ModelLabRuntimeCheck = { installed: ModelLabRuntimeVersions; available: ModelLabRuntimeReleases; updateAvailable: boolean };

/** The steps of an environment update, in order. */
export type ModelLabRuntimeUpdateStage = "installing" | "testing" | "switching" | "done";

/** An environment update: its versions, where it is, how long it has run, and how it ended (its error and the last output lines). */
export type ModelLabRuntimeUpdate = {
  id: string;
  status: ModelLabTrainingStatus;
  stage: ModelLabRuntimeUpdateStage;
  unslothVersion: string;
  unslothZooVersion: string;
  llamaCppTag: string;
  createdUtc: string;
  finishedUtc: string | null;
  elapsedSeconds: number;
  error: string | null;
  failureTail: string[];
};
