import { Icon, type IconName } from "../ui/icons";
import { useMediaQuery } from "../ui/useMediaQuery";
import { type EstimateWords, estimateWords } from "./guidedModel";
import type { Estimate } from "./recipe";

const TONE_ICON: Record<EstimateWords["tone"], IconName> = { good: "checkCircle", warn: "alert", bad: "crossCircle", plain: "help" };

/** Whether the recipe fits, how long it takes and what it needs: the same place in every step. */
export function GuidedEstimate({ estimate, missingChoice }: { estimate: Estimate | null; missingChoice: boolean }) {
  if (estimate === null) {
    return (
      <div className="lg-estimate" role="status">
        <p className="lg-verdict">
          <Icon name="help" />
          {missingChoice ? "No estimate yet" : "Cannot tell for this model"}
        </p>
        <p className="lg-small">
          {missingChoice
            ? "It appears once a starting model and examples are picked."
            : "The lab has no figures for it, so memory, time and disk space are open. You can still start; a short run first is the safest way to find out."}
        </p>
      </div>
    );
  }
  const words = estimateWords(estimate);
  return (
    <div className="lg-estimate">
      <div role="status">
        <p className={`lg-verdict lg-tone-${words.tone}`}>
          <Icon name={TONE_ICON[words.tone]} />
          <span>
            {words.verdict}
            <span className="lg-estimate-memory">: {words.memory}</span>
          </span>
        </p>
        <p className="lg-small lg-estimate-needs">
          Takes {words.time}. Needs <span className={words.diskShort ? "lg-short" : undefined}>{words.disk}</span>. These are estimates.
        </p>
      </div>
      {estimate.cardGb !== null && (
        <div className={`lg-gauge lg-tone-${words.tone}`} aria-hidden="true">
          <span style={{ width: `${Math.min(100, (estimate.totalGb / estimate.cardGb) * 100)}%` }} />
        </div>
      )}
      <Warnings warnings={estimate.warnings} />
    </div>
  );
}

/** Things to know before the start. On a narrow screen they fold behind their number, so that the question keeps its room. */
function Warnings({ warnings }: { warnings: string[] }) {
  const roomy = useMediaQuery("(min-width: 900px)");
  if (warnings.length === 0) return null;
  const list = (
    <ul className="lg-warnings">
      {warnings.map((warning) => (
        <li key={warning}>
          <Icon name="alert" size={14} />
          <span>{warning}</span>
        </li>
      ))}
    </ul>
  );
  if (roomy) return list;
  return (
    <details className="lg-more">
      <summary>{warnings.length === 1 ? "1 thing to know first" : `${warnings.length} things to know first`}</summary>
      {list}
    </details>
  );
}
