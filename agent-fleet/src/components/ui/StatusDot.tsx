import { cx } from "./cx";

export type DotTone = "ready" | "busy" | "waiting" | "off" | "down";

/** A coloured dot for a state. It is decoration: say the state in words next to it. */
export function StatusDot({ tone, className }: { tone: DotTone; className?: string }) {
  return <span aria-hidden="true" className={cx("ui-dot", tone !== "off" && `ui-dot-${tone}`, className)} />;
}
