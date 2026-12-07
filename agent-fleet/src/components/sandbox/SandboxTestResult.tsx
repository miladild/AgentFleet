import type { SandboxConfig, SandboxPayload } from "@/wire/sandbox";
import type { SandboxTestResult as TestResult } from "@/wire/sandbox";
import { button } from "./sandboxSettingsModel";

/** What a Test press found: each step, the machine's identity, and the offer to download the container images. */
export function SandboxTestResult({
  test,
  saved,
  sameMachine,
  prep,
  busy,
  onPrepare: prepare,
}: {
  test: TestResult;
  saved: SandboxConfig;
  sameMachine: boolean;
  prep: SandboxPayload["prepare"];
  busy: string | null;
  onPrepare: () => void;
}) {
  return (
    <div className={`text-xs rounded p-2 border space-y-1.5 ${test.ok ? "bg-emerald-500/10 border-emerald-500/30" : "bg-red-500/10 border-red-500/30"}`}>
      {test.steps.map((step) => (
        <div key={step.name}>
          <p className={step.ok ? "text-emerald-300" : "text-red-300"}>
            {step.ok ? "✓" : "✕"} {step.name}: <span className="text-neutral-300">{step.detail}</span>
          </p>
          {step.hint && <p className="text-neutral-400 pl-4">{step.hint}</p>}
        </div>
      ))}
      {test.hostKey && (
        <p className="text-neutral-400">
          That machine&apos;s identity: <span className="font-mono text-neutral-300">{test.hostKey}</span>.{" "}
          {test.hostKey === saved.hostKey && sameMachine ? "Already remembered." : "Save to remember it: the fleet will then refuse any other machine at that address."}
        </p>
      )}
      {test.ok && test.missingImages.length > 0 && prep?.state !== "running" && (
        <div className="flex flex-wrap items-center gap-2 pt-1">
          <span className="text-neutral-300">Not downloaded yet: {test.missingImages.join(", ")}. The first run would spend its time limit downloading.</span>
          <button type="button" onClick={prepare} disabled={busy !== null} className={button}>
            Download them now (about 250 MB)
          </button>
        </div>
      )}
      {test.ok && test.missingImages.length === 0 && <p className="text-emerald-300">The container images are downloaded. The sandbox is ready.</p>}
    </div>
  );
}
