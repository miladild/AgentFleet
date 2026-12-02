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
