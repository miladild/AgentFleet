import type { PlanRequirement } from "@/wire/plan";
import { requirementRows } from "./planRequirements";

/** The requirements the tests have to cover, read-only, each with the names of the tests that cover it. */
export function RequirementsSection({ requirements }: { requirements: PlanRequirement[] | null | undefined }) {
  const rows = requirementRows(requirements);
  if (rows.length === 0) return null;
  return (
    <div>
      <div className="text-[10px] uppercase tracking-wide text-neutral-500 mb-0.5">Requirements</div>
      <ul className="space-y-1 text-xs text-neutral-300">
        {rows.map((row) => (
          <li key={row.id}>
            <span className="font-mono text-neutral-400">{row.id}</span> {row.text}
            <div className="text-[11px] text-neutral-500">{row.coverage}</div>
          </li>
        ))}
      </ul>
    </div>
  );
}

/**
 * A titled bullet list for a plan section such as assumptions or risks.
 * Renders nothing when the list is empty.
 */
export function Section({ title, items }: { title: string; items: string[] }) {
  if (items.length === 0) return null;
  return (
    <div>
      <div className="text-[10px] uppercase tracking-wide text-neutral-500 mb-0.5">{title}</div>
      <ul className="list-disc pl-4 text-xs text-neutral-300 space-y-0.5">
        {items.map((item, i) => (
          <li key={i}>{item}</li>
        ))}
      </ul>
    </div>
  );
}
