/**
 * One measured context size for a machine: how much of the model sat on the graphics card,
 * the speed, and whether the run fitted.
 */
export type FitSizeResult = {
  context: number;
  status: string;
  gpuShare: number | null;
  tokensPerSecond: number | null;
  loadSeconds: number | null;
  detail: string | null;
  completedAtUtc: string;
  reused?: boolean;
};

export type FitRecommendation = {
  context: number | null;
  doesNotFullyFit: boolean;
  reason: string;
};

/** The latest fit measurement for one machine and model, with its per-size results and the size the backend recommends. */
export type FitLatestResult = {
  node: string;
  model: string;
  results: FitSizeResult[];
  recommendation: FitRecommendation;
  measuredAtUtc: string;
  stale: boolean;
  staleReason: string | null;
  // The share of the model that had to sit in graphics memory for a size to count as on the card, as the backend
  // judged this result. A backend that does not send it is read with DEFAULT_FULL_CARD_SHARE.
  fullFitShare?: number;
};

export type SetupFitSummary = {
  line: string;
  replacesStaticReason: boolean;
};

/** A fit measurement job as the backend reports it, with the sizes measured so far and its state. */
export type FitJob = {
  id: string;
  node: string;
  model: string;
  state: string;
  currentContext: number | null;
  results: FitSizeResult[];
  recommendation: FitLatestResult["recommendation"];
  startedAtUtc: string;
  finishedAtUtc: string | null;
  reason: string | null;
};

export type BenchModelGroup = {
  node: string;
  model: string;
  runs: number;
  doneAndCorrect: number;
  falseAccepts: number;
  parked: number;
  timedOut: number;
  errors: number;
  tasks: string[];
  tooFew: boolean;
  lastRunUtc: string;
};

/** One earlier import of bench results: when it happened, its optional label, and how many rows it held. */
export type BenchImport = {
  importId: string;
  label: string | null;
  importedAtUtc: string;
  rows: number;
};

/** Bench results as the Models tab shows them: the model groups, the import history, and the day window they cover when the backend gives one. */
export type BenchModels = {
  days: number | null;
  groups: BenchModelGroup[];
  imports: BenchImport[];
};

/** What the backend reports after a bench results import: runs added, runs already stored, lines skipped, and the models named. */
export type BenchImportResult = {
  imported: number;
  duplicates: number;
  skipped: number;
  models: string[];
};

/** The work scorecards from the backend: steps each model worked and did on its own, and per-machine counts of rescues, infrastructure problems and skipped steps. */
export type WorkScorecards = {
  models?: Array<{
    node: string | null;
    model: string;
    stepsWorked: number;
    stepsDoneOnOwn: number;
    rescuedByNode?: Record<string, number>;
    parksByFailureSignature?: Record<string, number>;
  }>;
  infrastructureRoundsByNode?: Record<string, number>;
  skippedButCountedDoneByNode?: Record<string, number>;
  truncatedPlans?: number;
};
