import { SegmentedControl } from "../ui";
import { LENGTH_STEPS } from "./estimateModel";
import { nearestStep } from "./memoryMapModel";
import type { Recipe, RecipeSetting } from "./recipe";
import { COMPRESSIONS, LORA_RANKS, SETTINGS } from "./recipeSettings";

type MapSettingProps = { setting: RecipeSetting; recipe: Recipe; change: (patch: Partial<Recipe>) => void };

/** What the two directions are called where "more" and "less" do not match the choices. */
const EFFECT_NAMES: Partial<Record<RecipeSetting, [string, string]>> = {
  compression: ["Large", "Small"],
  includeBaseline: ["Yes", "No"],
};

/** One setting beside the block it changes: what it is, the control, and what more and less of it do. */
export function MapSetting({ setting, recipe, change }: MapSettingProps) {
  const text = SETTINGS[setting];
  const [more, less] = EFFECT_NAMES[setting] ?? ["More", "Less"];
  return (
    <div className="lm-setting">
      <p className="lm-setting-head">
        <b>{text.name}</b> <span className="lm-muted">{text.term}</span>
        <span className="lm-setting-value">{valueText(setting, recipe)}</span>
      </p>
      <p className="lm-muted">{text.about}</p>
      <SettingControl setting={setting} recipe={recipe} change={change} />
      <dl className="lm-effects">
        <div>
          <dt>{more}</dt>
          <dd>{text.more}</dd>
        </div>
        <div>
          <dt>{less}</dt>
          <dd>{text.less}</dd>
        </div>
      </dl>
    </div>
  );
}

/** Only the settings that change the size of a block have a control here. */
function SettingControl({ setting, recipe, change }: MapSettingProps) {
  const label = SETTINGS[setting].name;
  switch (setting) {
    case "maxSeqLength":
      return <StepSlider label={label} steps={LENGTH_STEPS} value={recipe.maxSeqLength} unit="tokens" onChange={(maxSeqLength) => change({ maxSeqLength })} />;
    case "batchSize":
      return (
        <SegmentedControl
          label={label}
          value={String(recipe.batchSize)}
          options={["1", "2", "4", "8"].map((value) => ({ value, label: value }))}
          onChange={(value) => change({ batchSize: Number(value) })}
        />
      );
    case "loraRank":
      return (
        <SegmentedControl
          label={label}
          value={String(recipe.loraRank)}
          options={LORA_RANKS.map((rank) => ({ value: String(rank), label: String(rank) }))}
          onChange={(value) => change({ loraRank: Number(value) })}
        />
      );
    case "compression":
      return (
        <SegmentedControl
          label={label}
          value={recipe.compression}
          options={COMPRESSIONS.map(({ id, name }) => ({ value: id, label: name }))}
          onChange={(compression) => change({ compression })}
        />
      );
    case "includeBaseline":
      return (
        <SegmentedControl
          label={label}
          value={recipe.includeBaseline ? "yes" : "no"}
          options={[
            { value: "yes", label: "Yes" },
            { value: "no", label: "No" },
          ]}
          onChange={(value) => change({ includeBaseline: value === "yes" })}
        />
      );
    default:
      return null;
  }
}

function valueText(setting: RecipeSetting, recipe: Recipe): string | null {
  if (setting === "maxSeqLength") return `${recipe.maxSeqLength.toLocaleString("en-US")} tokens`;
  if (setting === "batchSize") return String(recipe.batchSize);
  return null;
}

/** A slider that goes through a list of values. A value that is not in the list shows at the nearest one. */
export function StepSlider({
  label,
  steps,
  value,
  unit,
  onChange,
}: {
  label: string;
  steps: readonly number[];
  value: number;
  unit: string;
  onChange: (value: number) => void;
}) {
  return (
    <input
      type="range"
      className="lm-slider"
      min={0}
      max={steps.length - 1}
      step={1}
      value={nearestStep(steps, value)}
      aria-label={label}
      aria-valuetext={`${value.toLocaleString("en-US")} ${unit}`}
      onChange={(event) => onChange(steps[Number(event.target.value)])}
    />
  );
}
