import { ButtonLink } from "../ui/Button";
import { Icon } from "../ui/icons";

/** Opens the model lab in this tab. The page has its own way back to the chat. */
export function ModelLabLink({ className, iconOnly }: { className?: string; iconOnly?: boolean }) {
  return (
    <ButtonLink
      href="/model-lab"
      size="sm"
      variant="ghost"
      icon="brand"
      iconOnly={iconOnly}
      className={className}
      aria-label={iconOnly ? "Model lab" : undefined}
      title="Make variants of your models and see which settings reach plan runs"
    >
      {!iconOnly && "Model lab"}
    </ButtonLink>
  );
}
