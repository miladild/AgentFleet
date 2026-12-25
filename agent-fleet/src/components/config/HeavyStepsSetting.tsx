import type { FleetConfigData } from "@/wire/config";

/** Whether the hub's model writes the heavy steps of a plan in Conservative mode; their files and checks stay on a worker. */
export function HeavyStepsSetting({ draft, setDraft }: { draft: FleetConfigData; setDraft: (next: FleetConfigData) => void }) {
  return (
    <section aria-labelledby="heavy-steps-title" className="space-y-1">
      <h3 id="heavy-steps-title" className="text-xs uppercase tracking-wide text-neutral-500 mb-1">
        Heavy steps
      </h3>
      <label className="flex items-center gap-2 text-xs text-neutral-300">
        <input
          type="checkbox"
          checked={draft.plan?.heavyStepsOnHub ?? false}
          aria-describedby="heavy-steps-hint"
          onChange={(event) => setDraft({ ...draft, plan: { ...(draft.plan ?? {}), heavyStepsOnHub: event.target.checked } })}
        />
        Let the hub&apos;s model write heavy steps in Conservative mode
      </label>
      <p id="heavy-steps-hint" className="text-[11px] text-neutral-600">
        The files and the check stay on a worker. When this is off, or the hub is not ready, that worker&apos;s model writes the
        step. Worker-only steps, tests steps and steps pinned to a machine stay off the hub.
      </p>
    </section>
  );
}
