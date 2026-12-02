/** How a finished plan was checked: by its own tests only, or also by a second opinion that agreed. */
export type PlanEvidence ="own-check-only" | "second-opinion-agreed";

const LABELS: Record<PlanEvidence, string> = {
  "own-check-only": "Accepted on its own tests, not independently verified",
  "second-opinion-agreed": "Checked by a second opinion as well",
};

const TONES: Record<PlanEvidence, "amber" | "green"> = {
  "own-check-only": "amber",
  "second-opinion-agreed": "green",
};

const TONE_CLASSES = {
  amber: "border-amber-700/60 bg-amber-950/40 text-amber-200",
  green: "border-emerald-700/60 bg-emerald-950/40 text-emerald-200",
} as const;

/** The sentence shown for a plan's evidence, or null when the plan has none to show. */
export function planEvidenceLabel(evidence: PlanEvidence | null | undefined): string | null {
  return evidence ? LABELS[evidence] ?? null : null;
}

/** The tone for a plan's evidence: amber when only its own tests checked it, green when a second opinion agreed. */
export function planEvidenceTone(evidence: PlanEvidence | null | undefined): "amber" | "green" | null {
  return evidence ? TONES[evidence] ?? null : null;
}

/** The Tailwind classes for a plan's evidence badge, or an empty string when there is no evidence. */
export function planEvidenceClass(evidence: PlanEvidence | null | undefined): string {
  const tone = planEvidenceTone(evidence);
  return tone ? TONE_CLASSES[tone] : "";
}
