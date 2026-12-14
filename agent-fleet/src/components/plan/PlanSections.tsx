import type { PlanRequirement } from "@/wire/plan";
import { requirementRows } from "./planRequirements";

/** The requirements the tests have to cover, read-only, each with the names of the tests that cover it. */
export function RequirementsSection({ requirements }: { requirements: PlanRequirement[] | null | undefined }) {
  const rows = requirementRows(requirements);
  if (rows.length === 0) return null;
  return (
    <details className="plan-mini">
      <summary>Requirements ({rows.length})</summary>
      <ul className="plan-mini-list">
        {rows.map((row) => (
          <li key={row.id}>
            <span className="plan-mono">{row.id}</span> {row.text}
            <div className="plan-muted">{row.coverage}</div>
          </li>
        ))}
      </ul>
    </details>
  );
}

/**
 * A titled list for a plan section such as assumptions or risks, folded behind a chip that shows its count.
 * Renders nothing when the list is empty. Open questions pass defaultOpen so they are read before approval.
 */
export function Section({ title, items, defaultOpen }: { title: string; items: string[]; defaultOpen?: boolean }) {
  if (items.length === 0) return null;
  return (
    <details className="plan-mini" open={defaultOpen}>
      <summary>
        {title} ({items.length})
      </summary>
      <ul className="plan-mini-list">
        {items.map((item, i) => (
          <li key={i}>{item}</li>
        ))}
      </ul>
    </details>
  );
}
