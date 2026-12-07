import type { OllamaMachine } from "@/wire/setup";
import { platformName } from "./ollamaUpdatePresentation";
import { CopyCommand } from "./CopyCommand";

/** The steps to update a machine by hand, for a machine the fleet cannot update itself. */
export function ManualSteps({ machine }: { machine: OllamaMachine }) {
  if (machine.manualSteps.length === 0) return null;
  return (
    <details className="text-[11px] text-neutral-400">
      <summary className="cursor-pointer text-sky-400 hover:underline">Update it by hand</summary>
      <div className="space-y-2 pt-1.5">
        {machine.manualSteps.map((step) => (
          <div key={step.platform} className="space-y-1">
            <p className="text-neutral-300">
              {platformName(step.platform)}:{" "}
              <a href={step.url} target="_blank" rel="noreferrer" className="font-mono text-sky-400 hover:underline">
                {step.asset}
              </a>
            </p>
            <p>
              SHA-256 of the file:{" "}
              {step.sha256 ? <span className="font-mono break-all text-neutral-300">{step.sha256}</span> : "not listed by the release, so it cannot be verified"}
            </p>
            {step.commands.map((command) => (
              <CopyCommand key={command} command={command} />
            ))}
            <p className="text-neutral-500">{step.note}</p>
          </div>
        ))}
      </div>
    </details>
  );
}
