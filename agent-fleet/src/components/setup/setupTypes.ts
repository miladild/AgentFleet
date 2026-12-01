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

export type SetupAction = { kind: "pull" | "start-ollama" | "tab"; label: string; url?: string | null; model?: string | null; tab?: string | null };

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

export type ModelSuggestion = { model: string; downloadGb: number | null; why: string; recommended: boolean };

export type HubInfo = { hostname: string; osFamily: "windows" | "linux" | "macos"; addresses: string[]; backendOnLan: boolean; backendUrls: string[] };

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
