import { useId, useState, type ReactNode } from "react";
import { cx } from "../ui/cx";
import { SegmentedControl } from "../ui/SegmentedControl";
import { numberText, parseNumber } from "./guidedModel";
import type { Recipe, RecipeSetting } from "./recipe";
import { settingProblem } from "./recipeModel";
import { COMPRESSIONS, LORA_RANKS, RANGES, SETTINGS } from "./recipeSettings";

type SettingsProps = { recipe: Recipe; change: (patch: Partial<Recipe>) => void };
type NumberSetting = keyof typeof RANGES;

const RANK_NAMES: Record<(typeof LORA_RANKS)[number], string> = { 8: "Slim, 8", 16: "Normal, 16", 32: "Roomy, 32", 64: "Large, 64" };

/** Every setting behind the named choices, each with what more and less of it do. */
export function ExactSettings({ recipe, change }: SettingsProps) {
  return (
    <div className="lg-settings">
      <SliderSetting setting="epochs" step={1} show={(value) => (value === 1 ? "once" : `${value} times`)} recipe={recipe} change={change} />
      <SliderSetting setting="maxSeqLength" step={256} show={(value) => `${value.toLocaleString("en-US")} tokens`} recipe={recipe} change={change} />
      <SliderSetting setting="batchSize" step={1} show={String} recipe={recipe} change={change} />
      <NumberField setting="learningRate" recipe={recipe} change={change} />
      <NumberField setting="maxSteps" recipe={recipe} change={change} />
      <Setting setting="loraRank">
        <SegmentedControl
          className="lg-seg"
          label={SETTINGS.loraRank.name}
          value={String(recipe.loraRank)}
          options={LORA_RANKS.map((rank) => ({ value: String(rank), label: RANK_NAMES[rank] }))}
          onChange={(rank) => change({ loraRank: Number(rank) })}
        />
      </Setting>
      <Setting setting="compression">
        <SegmentedControl
          className="lg-seg"
          label={SETTINGS.compression.name}
          value={recipe.compression}
          options={COMPRESSIONS.map((entry) => ({ value: entry.id, label: entry.name }))}
          onChange={(compression) => change({ compression })}
        />
      </Setting>
    </div>
  );
}

/** One setting: its plain name, the specialists' name, what it is, the control, and what more and less of it do. */
function Setting({ setting, inputId, value, children }: { setting: RecipeSetting; inputId?: string; value?: string; children: ReactNode }) {
  const words = SETTINGS[setting];
  return (
    <div className="lg-setting">
      <div className="lg-setting-head">
        {inputId ? (
          <label htmlFor={inputId} className="lg-strong">
            {words.name}
          </label>
        ) : (
          <span className="lg-strong">{words.name}</span>
        )}
        <span className="lg-small">{words.term}</span>
        {value && <output className="lg-setting-value">{value}</output>}
      </div>
      <p className="lg-small">{words.about}</p>
      {children}
      <dl className="lg-effects">
        <div>
          <dt>More</dt>
          <dd>{words.more}</dd>
        </div>
        <div>
          <dt>Less</dt>
          <dd>{words.less}</dd>
        </div>
      </dl>
    </div>
  );
}

function SliderSetting({ setting, step, show, recipe, change }: SettingsProps & { setting: NumberSetting; step: number; show: (value: number) => string }) {
  const id = useId();
  const value = recipe[setting];
  const { min, max } = RANGES[setting];
  return (
    <Setting setting={setting} inputId={id} value={show(value)}>
      <input
        id={id}
        className="lg-slider"
        type="range"
        min={min}
        max={max}
        step={step}
        value={value}
        aria-valuetext={show(value)}
        onChange={(event) => change({ [setting]: Number(event.target.value) })}
      />
    </Setting>
  );
}

/** A typed number. The recipe takes it only while it is valid; until then, and after leaving the field, the value from before counts. */
function NumberField({ setting, recipe, change }: SettingsProps & { setting: NumberSetting }) {
  const id = useId();
  const [typing, setTyping] = useState<{ text: string; before: number } | null>(null);
  const problem = typing === null ? null : settingProblem(setting, parseNumber(typing.text) ?? Number.NaN);
  const type = (text: string) => {
    const before = typing?.before ?? recipe[setting];
    const value = parseNumber(text);
    const wanted = value !== null && settingProblem(setting, value) === null ? value : before;
    setTyping({ text, before });
    if (wanted !== recipe[setting]) change({ [setting]: wanted });
  };
  return (
    <Setting setting={setting} inputId={id}>
      <input
        id={id}
        className="ui-input lg-number"
        inputMode="decimal"
        autoComplete="off"
        value={typing?.text ?? numberText(recipe[setting])}
        aria-invalid={problem !== null}
        aria-describedby={`${id}-help`}
        onChange={(event) => type(event.target.value)}
        onBlur={() => setTyping(null)}
      />
      <p id={`${id}-help`} role="status" className={cx("lg-small lg-number-help", problem !== null && "lg-problem")}>
        {problem !== null && typing !== null
          ? `${problem} Until then it stays at ${numberText(typing.before)}.`
          : `Standard: ${numberText(RANGES[setting].start)}. At most ${RANGES[setting].max.toLocaleString("en-US")}.`}
      </p>
    </Setting>
  );
}
