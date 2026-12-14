import type { PlanEvidence } from "@/wire/plan";

const LABELS: Record<PlanEvidence, string> = {
  "own-check-only": "Accepted on its own tests, not independently verified",
  "second-opinion-agreed": "Checked by a second opinion as well",
};

const TONES: Record<PlanEvidence, "amber" | "green"> = {
  "own-check-only": "amber",
  "second-opinion-agreed": "green",
};

const TONE_CLASSES = {
  amber: "plan-tone-amber",
  green: "plan-tone-green",
} as const;

/** The sentence shown for a plan's evidence, or null when the plan has none to show. */
export function planEvidenceLabel(evidence: PlanEvidence | null | undefined): string | null {
  return evidence ? LABELS[evidence] ?? null : null;
}

/** The tone for a plan's evidence: amber when only its own tests checked it, green when a second opinion agreed. */
export function planEvidenceTone(evidence: PlanEvidence | null | undefined): "amber" | "green" | null {
  return evidence ? TONES[evidence] ?? null : null;
}

/** The classes (plan-tone-amber or plan-tone-green, see plan.css) for a plan's evidence badge, or an empty string when there is no evidence. */
export function planEvidenceClass(evidence: PlanEvidence | null | undefined): string {
  const tone = planEvidenceTone(evidence);
  return tone ? TONE_CLASSES[tone] : "";
}
