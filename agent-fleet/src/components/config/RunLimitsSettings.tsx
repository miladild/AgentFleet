import type { FleetConfigData } from "@/wire/config";
import { HeavyStepsSetting } from "./HeavyStepsSetting";
import { LimitNumberField } from "./LimitNumberField";
import { fallbackPlaceholder, inEffectText, limitError, rangeHint, RUN_LIMIT_FIELDS, withLimit } from "./runLimitsModel";
import { TestWriterSetting } from "./TestWriterSetting";

/**
 * Run limits tab: the fleet-wide time and count limits of a plan run (empty means the environment value or the default), whether
 * the hub writes heavy steps, and who writes the tests of a tests-first plan.
 */
export function RunLimitsSettings({ draft, setDraft }: { draft: FleetConfigData; setDraft: (next: FleetConfigData) => void }) {
  return (
    <div className="space-y-6">
      <FleetLimits draft={draft} setDraft={setDraft} />
      <HeavyStepsSetting draft={draft} setDraft={setDraft} />
      <TestWriterSetting draft={draft} setDraft={setDraft} />
    </div>
  );
}

// The fleet-wide limits, each a number field with its range and what is in effect.
function FleetLimits({ draft, setDraft }: { draft: FleetConfigData; setDraft: (next: FleetConfigData) => void }) {
  const ranges = draft.limitRanges;
  if (!ranges) return <p className="text-sm text-neutral-500">The backend does not report run limits yet.</p>;
  return (
    <section aria-labelledby="run-limits-title" className="space-y-4">
      <div>
        <h3 id="run-limits-title" className="text-xs uppercase tracking-wide text-neutral-500 mb-1">
          Run limits
        </h3>
        <p className="text-xs text-neutral-500">
          How long and how much a plan run may work. Leave a field empty to use the value shown in it. Time limits can differ
          per machine, because machines run at different speeds: set a machine&apos;s own time per round in its settings on the
          Machines tab. The counts are fleet-wide, so runs stay comparable.
        </p>
      </div>
      <div className="grid grid-cols-2 gap-4">
        {RUN_LIMIT_FIELDS.map((field) => {
          const range = ranges[field.name];
          const value = draft.limits?.[field.name];
          return (
            <LimitNumberField
              key={field.name}
              id={`run-limit-${field.name}`}
              label={field.label}
              unit={range.unit}
              value={value}
              placeholder={fallbackPlaceholder(range.fallback)}
              hints={[field.help, `Allowed: ${rangeHint(range)}.`, inEffectText(draft.limitsInEffect?.[field.name], range.unit)]}
              error={limitError(value, range, field.label, "the environment or default value")}
              onChange={(next) => setDraft(withLimit(draft, field.name, next))}
            />
          );
        })}
      </div>
    </section>
  );
}
