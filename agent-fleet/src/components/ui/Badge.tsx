import type { HTMLAttributes } from "react";
import { cx } from "./cx";

/** A small count. Amber means something waits for the user. */
export function Badge({ neutral, className, ...props }: HTMLAttributes<HTMLSpanElement> & { neutral?: boolean }) {
  return <span {...props} className={cx("ui-badge", neutral && "ui-badge-neutral", className)} />;
}

export type PillTone = "plain" | "amber" | "green" | "red" | "blue";

/** A rounded label for a state. */
export function Pill({ tone = "plain", className, ...props }: HTMLAttributes<HTMLSpanElement> & { tone?: PillTone }) {
  return <span {...props} className={cx("ui-pill", tone !== "plain" && `ui-pill-${tone}`, className)} />;
}
