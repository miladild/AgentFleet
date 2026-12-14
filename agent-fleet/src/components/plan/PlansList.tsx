import type { PlanSummary } from "@/wire/plan";
import { planProgressText, statusWords } from "../shared/textFormat";
import { Pill, type PillTone } from "../ui/Badge";
import { ButtonLink } from "../ui/Button";
import { Icon, type IconName } from "../ui/icons";

/** How each plan status reads in the list: its words, the colour of its pill and its icon. */
const STATE: Record<string, { text: string; tone: PillTone; icon: IconName }> = {
  "awaiting-approval": { text: "Waiting for your approval", tone: "amber", icon: "pause" },
  approved: { text: "Approved", tone: "blue", icon: "check" },
  running: { text: "Running", tone: "blue", icon: "loader" },
  blocked: { text: "Blocked", tone: "red", icon: "alert" },
  done: { text: "Done", tone: "green", icon: "checkCircle" },
  rejected: { text: "Rejected", tone: "plain", icon: "crossCircle" },
};

/** Every plan, newest first, each with a link to watch it live. */
export function PlansList({ plans, onSelect }: { plans: PlanSummary[]; onSelect: (planId: string) => void }) {
  if (plans.length === 0) {
    return (
      <p className="panel-empty">
        No plans yet. Turn on Plan mode and ask for a change: the agent explores, proposes a plan, and waits
        for your approval before touching anything.
      </p>
    );
  }
  return (
    <ul className="plan-list">
      {plans.map((plan) => {
        const state = STATE[plan.status] ?? { text: statusWords(plan.status), tone: "plain" as const, icon: "pending" as const };
        return (
          <li key={plan.id} className="plan-item">
            <button type="button" onClick={() => onSelect(plan.id)} className="plan-open">
              <Pill tone={state.tone}>
                <Icon name={state.icon} size={13} />
                {state.text}
              </Pill>
              <span className="plan-title">{plan.title}</span>
              <span className="plan-meta">{planProgressText(plan)}</span>
            </button>
            {plan.status !== "rejected" && (
              <ButtonLink
                href={`/live/${plan.id}`}
                target="_blank"
                rel="noreferrer"
                size="sm"
                variant="ghost"
                icon="live"
                title="Watch this plan live"
                className="plan-live"
              >
                Live
              </ButtonLink>
            )}
          </li>
        );
      })}
    </ul>
  );
}
