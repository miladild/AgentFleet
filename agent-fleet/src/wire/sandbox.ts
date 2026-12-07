/** The sandbox settings as the backend saves them. A null field is unset, and the form uses its default for it. */
export type SandboxConfig = {
  mode: string | null;
  host: string | null;
  port: number | null;
  user: string | null;
  keyPath: string | null;
  sudo: boolean | null;
  timeoutSeconds: number | null;
  hostKey: string | null;
};

export type PrepareStatus = { state: "running" | "done" | "failed"; step: string; output: string | null; error: string | null } | null;

/** What the setup sandbox endpoint returns to the settings panel: the saved settings, the machine in use, the key on this computer and any prepare job. */
export type SandboxPayload = {
  saved: SandboxConfig;
  active: { mode: "off" | "local" | "ssh"; summary: string; host: string; hostKey: string | null };
  key: { path: string; exists: boolean; publicKey: string | null; problem: string | null };
  defaultKeyPath: string;
  defaultUser: string;
  dockerOnThisMachine: boolean;
  prepare: PrepareStatus;
  message: string | null;
};

export type TestStep = { name: string; ok: boolean; detail: string; hint: string | null };

/** The outcome of a sandbox connection test: each step's result, the host key the test saw, and any sandbox images that are missing. */
export type SandboxTestResult = { ok: boolean; steps: TestStep[]; hostKey: string | null; missingImages: string[] };
