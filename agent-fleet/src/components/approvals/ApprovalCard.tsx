import { Button } from "../ui/Button";
import { describeApproval, formatCountdown } from "./approvalPresentation";
import type { Shown } from "./useApprovalList";

/** One waiting request: the tool, what it asks, its countdown, and the approve and reject buttons. */
export function ApprovalCard({
  item,
  now,
  failure,
  onDecide,
}: {
  item: Shown;
  now: number;
  failure: string | undefined;
  onDecide: (decision: "approve" | "reject") => void;
}) {
  const titleId = `approval-${item.id}`;
  return (
    <article aria-labelledby={titleId} className="approval-card">
      <div className="approval-head">
        <span className="approval-tool">{item.tool}</span>
        <span role="timer" className="approval-timer">
          Time left {formatCountdown(Math.ceil((item.dueAtMs - now) / 1000))}
        </span>
      </div>
      <p id={titleId} className="approval-text">{describeApproval(item)}</p>
      <pre className="approval-args">{item.arguments}</pre>
      {failure && <p className="approval-error">{failure}</p>}
      <div className="approval-actions">
        <Button variant="primary" size="sm" onClick={() => onDecide("approve")}>
          Approve
        </Button>
        <Button size="sm" onClick={() => onDecide("reject")}>
          Reject
        </Button>
      </div>
    </article>
  );
}
