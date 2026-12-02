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

type PrepareStatus = { state: "running" | "done" | "failed"; step: string; output: string | null; error: string | null } | null;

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

type TestStep = { name: string; ok: boolean; detail: string; hint: string | null };
export type SandboxTestResult = { ok: boolean; steps: TestStep[]; hostKey: string | null; missingImages: string[] };

export type SandboxForm = { mode: "auto" | "off" | "local" | "ssh"; host: string; port: string; user: string; keyPath: string; sudo: boolean; timeoutSeconds: string };

export const MODES: { value: SandboxForm["mode"]; label: string; hint: string }[] = [
  { value: "auto", label: "Automatic", hint: "Docker on this computer if it has it, otherwise off." },
  { value: "local", label: "This computer", hint: "Docker Desktop (Windows, macOS) or Docker Engine (Linux) here." },
  { value: "ssh", label: "Another machine, over SSH", hint: "A Linux machine with Docker. The fleet signs in with its own key." },
  { value: "off", label: "Off", hint: "No sandbox tool. Everything else works." },
];

export function toForm(payload: SandboxPayload): SandboxForm {
  const saved = payload.saved;
  const mode = (saved.mode ?? "auto") as SandboxForm["mode"];
  return {
    mode: MODES.some((m) => m.value === mode) ? mode : "auto",
    host: saved.host ?? "",
    port: String(saved.port ?? 22),
    user: saved.user ?? payload.defaultUser,
    keyPath: saved.keyPath ?? payload.defaultKeyPath,
    sudo: saved.sudo ?? false,
    timeoutSeconds: String(saved.timeoutSeconds ?? 20),
  };
}

export function toConfig(form: SandboxForm, hostKey: string | null): SandboxConfig {
  const ssh = form.mode === "ssh";
  return {
    mode: form.mode,
    host: form.host.trim() || null,
    port: ssh ? Number(form.port) || 22 : null,
    user: form.user.trim() || null,
    keyPath: form.keyPath.trim() || null,
    sudo: ssh ? form.sudo : null,
    timeoutSeconds: Number(form.timeoutSeconds) || null,
    hostKey,
  };
}

/** Whether the form names the machine the saved settings name, on the same port. */
export function isSameMachine(form: SandboxForm, saved: SandboxConfig): boolean {
  return (form.host.trim() || null) === (saved.host ?? null) && (Number(form.port) || 22) === (saved.port ?? 22);
}

/** The identity to remember: what the last test saw, or what is already remembered for this same machine. */
export function rememberedHostKey(test: SandboxTestResult | null, form: SandboxForm, saved: SandboxConfig): string | null {
  return test?.hostKey ?? (isSameMachine(form, saved) ? saved.hostKey : null);
}

export const input = "text-xs px-2 py-1 rounded bg-neutral-950 border border-neutral-700 text-neutral-200 font-mono";
export const button = "text-xs px-3 py-1.5 rounded-md bg-neutral-700 text-neutral-100 hover:bg-neutral-600 disabled:opacity-50";
