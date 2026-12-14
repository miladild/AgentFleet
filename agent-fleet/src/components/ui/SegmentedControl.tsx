import { cx } from "./cx";
import { Icon, type IconName } from "./icons";

export type SegmentOption<T extends string> = {
  value: T;
  /** The accessible name, and the visible text unless the control shows icons only. */
  label: string;
  icon?: IconName;
  title?: string;
};

/** A row (or column) of buttons of which one is pressed. */
export function SegmentedControl<T extends string>({
  label,
  value,
  options,
  onChange,
  iconsOnly,
  column,
  disabled,
  className,
}: {
  label: string;
  value: T | null;
  options: readonly SegmentOption<T>[];
  onChange: (value: T) => void;
  iconsOnly?: boolean;
  column?: boolean;
  disabled?: boolean;
  className?: string;
}) {
  return (
    <div role="group" aria-label={label} className={cx("ui-seg", iconsOnly && "ui-seg-icons", column && "ui-seg-column", className)}>
      {options.map((option) => (
        <button
          key={option.value}
          type="button"
          aria-label={iconsOnly ? option.label : undefined}
          aria-pressed={option.value === value}
          title={option.title}
          disabled={disabled}
          onClick={() => onChange(option.value)}
        >
          {option.icon && <Icon name={option.icon} size={15} />}
          {!iconsOnly && <span>{option.label}</span>}
        </button>
      ))}
    </div>
  );
}
