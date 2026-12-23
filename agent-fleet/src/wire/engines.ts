// The answers of /api/engines: which inference engines each machine has or could have, and the install and uninstall jobs.

export type EngineState = "installed" | "absent" | "unknown";
export type EngineFit = "fits" | "warning" | "blocked" | "unknown";
export type EngineAction = "install" | "uninstall";
export type EngineJobState = "running" | "done" | "failed" | "cancelled";

/** One engine on one machine. */
export type EngineInfo = {
  id: string;
  label: string;
  state: EngineState;
  version: string | null;
  /** Whether the machine's hardware can run the engine, with the reason. */
  fit: EngineFit;
  reason: string | null;
  canInstall: boolean;
  canUninstall: boolean;
  /** What to do by hand when the fleet cannot do it. */
  manualSteps: string[];
};

export type EngineMachine = {
  name: string;
  os: string;
  /** Whether the fleet may install and uninstall engines on this machine. */
  installsEnabled: boolean;
  engines: EngineInfo[];
};

export type EnginesReport = { machines: EngineMachine[] };

export type EngineJob = {
  id: string;
  machine: string;
  engine: string;
  action: EngineAction;
  state: EngineJobState;
  stage: string;
  doneBytes: number | null;
  totalBytes: number | null;
  message: string | null;
};
