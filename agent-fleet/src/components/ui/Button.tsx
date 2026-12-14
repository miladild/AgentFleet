import type { AnchorHTMLAttributes, ButtonHTMLAttributes, Ref } from "react";
import { cx } from "./cx";
import { Icon, type IconName } from "./icons";

export type ButtonVariant = "default" | "ghost" | "primary" | "danger";

type ButtonStyle = {
  variant?: ButtonVariant;
  size?: "sm" | "md";
  icon?: IconName;
  /** Only the icon shows; give the control an aria-label. */
  iconOnly?: boolean;
  wide?: boolean;
  className?: string;
};

/** The classes of a button, for an element this file does not draw. */
export function buttonClass({ variant = "default", size = "md", iconOnly, wide, className }: ButtonStyle = {}): string {
  return cx(
    "ui-btn",
    variant !== "default" && `ui-btn-${variant}`,
    size === "sm" && "ui-btn-sm",
    iconOnly && "ui-btn-icon",
    wide && "ui-btn-wide",
    className,
  );
}

export function Button({
  variant,
  size,
  icon,
  iconOnly,
  wide,
  className,
  children,
  ...props
}: ButtonStyle & ButtonHTMLAttributes<HTMLButtonElement> & { ref?: Ref<HTMLButtonElement> }) {
  return (
    <button type="button" {...props} className={buttonClass({ variant, size, iconOnly, wide, className })}>
      {icon && <Icon name={icon} size={size === "sm" ? 14 : 16} />}
      {children}
    </button>
  );
}

/** A link drawn as a button. */
export function ButtonLink({
  variant,
  size,
  icon,
  iconOnly,
  wide,
  className,
  children,
  ...props
}: ButtonStyle & AnchorHTMLAttributes<HTMLAnchorElement>) {
  return (
    <a {...props} className={buttonClass({ variant, size, iconOnly, wide, className })}>
      {icon && <Icon name={icon} size={size === "sm" ? 14 : 16} />}
      {children}
    </a>
  );
}
