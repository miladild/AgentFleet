// The setup report and model download shapes the backend sends (Setup/SetupTypes.cs, Common/SetupCheck.cs,
// Machines/ModelPullStatus.cs).

/** One model download as the setup page tracks it, with its progress as completed and total amounts. */
export type ModelPull = {
  id: string;
  url: string;
  model: string;
  state: "running" | "done" | "failed" | "cancelled";
  status: string;
  completed: number;
  total: number;
  error: string | null;
  startedAtUtc?: string;
  finishedAtUtc?: string | null;
};

type SetupAction = { kind: "pull" | "start-ollama" | "tab"; label: string; url?: string | null; model?: string | null; tab?: string | null };

/** One line of the setup report: a check, its result, and the fix or action it suggests. */
export type SetupCheck = {
  id: string;
  area: "machines" | "sandbox" | "tools" | "network";
  status: "ok" | "warn" | "fail" | "info";
  title: string;
  detail: string;
  fix?: string | null;
  command?: string | null;
  action?: SetupAction | null;
};

type ModelSuggestion = { model: string; downloadGb: number | null; why: string; recommended: boolean };

/** What the hub reports about itself: its name, operating system, addresses, and whether the backend is reachable over the LAN. */
export type HubInfo = { hostname: string; osFamily: "windows" | "linux" | "macos"; addresses: string[]; backendOnLan: boolean; backendUrls: string[] };

/** The setup report: hardware, model suggestions, the checks, and whether the fleet is ready to run. */
export type SetupReport = {
  firstRun: boolean;
  ready: boolean;
  hardware: {
    os: string;
    osFamily: string;
    ramGb: number;
    gpu: string | null;
    vramGb: number;
    unifiedMemory: boolean;
    modelsFolder: string;
    freeDiskGb: number | null;
  };
  suggestions: ModelSuggestion[];
  triageSuggestion: string;
  hub: HubInfo;
  checks: SetupCheck[];
};

/** The weekly block of the fleet config, as GET and PUT /api/fleet-config carry it. */
export type WeeklyProbeConfig = {
  enabled: boolean;
  dayOfWeek: string;
  startHour: number;
  hours: number;
};

/** A regression still open for a machine: when it began, and the reasons in the words the backend uses. */
export type WeeklyRegression = { since: string; summary: string };

export type WeeklyNodeStatus = {
  name: string;
  model: string;
  lastMeasuredUtc: string | null;
  regression: WeeklyRegression | null;
};

/** What GET /api/lab/weekly returns: the settings, the next window, the last complete run, and each worker. */
export type WeeklyStatus = WeeklyProbeConfig & {
  nextWindowStartUtc: string | null;
  lastRunUtc: string | null;
  nodes: WeeklyNodeStatus[];
};

/** What GET /api/setup/ollama-versions returns, and the jobs GET /api/setup/ollama-updates returns. */
export type OllamaManualStep = {
  platform: "windows" | "linux" | "macos";
  asset: string;
  url: string;
  sha256: string | null;
  commands: string[];
  note: string;
};

/** One Ollama machine as the versions report describes it: what it runs, whether it can be updated from here, and the manual steps when it cannot. */
export type OllamaMachine = {
  url: string;
  nodes: string[];
  answers: boolean;
  version: string | null;
  platform: string | null;
  updateMethod: "none" | "local" | "ssh-linux";
  upToDate: boolean;
  canUpdate: boolean;
  blockedReason: string | null;
  manualSteps: OllamaManualStep[];
};

/** The newest stable Ollama release and when the backend last checked for it. */
export type OllamaLatest = { version: string; publishedAtUtc: string | null; checkedAtUtc: string };

/** The versions report: every machine, the latest release, and whether a plan or an update is running, which blocks Update all. */
export type OllamaVersionsReport = {
  machines: OllamaMachine[];
  latest: OllamaLatest | null;
  planRunning: boolean;
  updateRunning: boolean;
};

/** One update job for a machine, from queued through running to done or failed. */
export type OllamaUpdateJob = {
  id: string;
  url: string;
  nodes: string[];
  state: "queued" | "running" | "done" | "failed";
  status: string;
  fromVersion: string | null;
  targetVersion: string;
  finalVersion: string | null;
  error: string | null;
};
