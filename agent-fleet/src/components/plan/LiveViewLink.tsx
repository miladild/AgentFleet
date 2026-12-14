import { ButtonLink } from "../ui/Button";
import { Icon } from "../ui/icons";

/** Opens the live view in a page of its own. */
export function LiveViewLink({ className, iconOnly }: { className?: string; iconOnly?: boolean }) {
  return (
    <ButtonLink
      href="/live"
      target="_blank"
      rel="noreferrer"
      size="sm"
      variant="ghost"
      icon="live"
      iconOnly={iconOnly}
      className={className}
      aria-label={iconOnly ? "Live view (opens a new tab)" : undefined}
      title="Watch the fleet live in a page of its own: a plan being worked out, or one running"
    >
      {!iconOnly && (
        <>
          Live view
          <Icon name="external" size={14} />
        </>
      )}
    </ButtonLink>
  );
}
