import type { SandboxPayload } from "@/wire/sandbox";
import { MODES, button, input, type SandboxForm } from "./sandboxSettingsModel";
import type { SandboxMessage } from "./useSandboxData";

/** What the sandbox tool does, and what is in use now. */
export function SandboxIntro({ summary }: { summary: string }) {
  return (
    <div className="text-xs text-neutral-400 space-y-1">
      <p>
        <code>run_sandboxed_code</code> lets the model run a Python, JavaScript or shell snippet and see its output. Each run gets a
        fresh Docker container with no access to your files, no root, 512 MB of memory and a time limit. It can reach the internet, so
        it can install packages.
      </p>
      <p className="text-neutral-500">In use now: {summary}.</p>
    </div>
  );
}

/** The choice of where the sandbox runs, one card per mode. */
export function SandboxModes({ mode, onChange }: { mode: SandboxForm["mode"]; onChange: (mode: SandboxForm["mode"]) => void }) {
  return (
    <div className="grid grid-cols-1 sm:grid-cols-2 gap-2">
      {MODES.map((option) => (
        <label
          key={option.value}
          className={`flex gap-2 items-start rounded-md border p-2 cursor-pointer ${
            mode === option.value ? "border-sky-500/60 bg-sky-500/10" : "border-neutral-700 hover:border-neutral-600"
          }`}
        >
          <input type="radio" className="mt-0.5" checked={mode === option.value} onChange={() => onChange(option.value)} />
          <span>
            <span className="block text-xs text-neutral-100">{option.label}</span>
            <span className="block text-[11px] text-neutral-500">{option.hint}</span>
          </span>
        </label>
      ))}
    </div>
  );
}

/** Shown for the local modes when Docker is not on this computer. */
export function DockerMissingNote({ mode }: { mode: SandboxForm["mode"] }) {
  return (
    <p className="text-xs text-amber-200 bg-amber-500/10 border border-amber-500/30 rounded p-2">
      Docker is not installed on this computer, so {mode === "auto" ? "Automatic means off" : "this will not work yet"}. Install
      Docker Desktop from docker.com (Windows, macOS) or Docker Engine (Linux), start it, then press Test. Or use another machine over SSH.
    </p>
  );
}

export function SandboxTimeLimit({ value, onChange }: { value: string; onChange: (value: string) => void }) {
  return (
    <label className="flex items-center gap-2 text-xs text-neutral-400">
      Time limit per run
      <input value={value} onChange={(e) => onChange(e.target.value)} className={`${input} w-14`} />
      seconds (1 to 120)
    </label>
  );
}

/** The test and save buttons, with the message of the last action. */
export function SandboxButtons({
  mode,
  busy,
  dirty,
  needsHost,
  message,
  onTest,
  onSave,
}: {
  mode: SandboxForm["mode"];
  busy: string | null;
  dirty: boolean;
  needsHost: boolean;
  message: SandboxMessage | null;
  onTest: () => void;
  onSave: () => void;
}) {
  return (
    <div className="flex flex-wrap items-center gap-2">
      {mode !== "off" && (
        <button type="button" onClick={onTest} disabled={busy !== null || needsHost} className={button}>
          {busy === "test" ? "Testing..." : "Test"}
        </button>
      )}
      <button
        type="button"
        onClick={onSave}
        disabled={busy !== null || !dirty}
        className="text-xs px-3 py-1.5 rounded-md bg-emerald-600/20 text-emerald-300 border border-emerald-600/40 hover:bg-emerald-600/30 disabled:opacity-40"
      >
        {busy === "save" ? "Saving..." : dirty ? "Save" : "Saved"}
      </button>
      {message && <span className={`text-xs ${message.error ? "text-red-300" : "text-neutral-400"}`}>{message.text}</span>}
    </div>
  );
}

/** The progress of the image preparation, while it runs and after it ends. */
export function SandboxPrepareNote({ prep }: { prep: NonNullable<SandboxPayload["prepare"]> }) {
  return (
    <p className={`text-xs ${prep.state === "failed" ? "text-red-300" : prep.state === "done" ? "text-emerald-300" : "text-neutral-400"}`}>
      {prep.state === "running"
        ? `Preparing the sandbox: ${prep.step}...`
        : prep.state === "done"
          ? `Sandbox ready. A test run printed: ${prep.output}`
          : `Preparing the sandbox failed while ${prep.step}: ${prep.error}`}
    </p>
  );
}
