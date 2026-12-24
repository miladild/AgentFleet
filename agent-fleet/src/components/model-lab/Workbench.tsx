"use client";

import { useEffect, useId, useRef, useState, type ReactNode } from "react";
import type { ModelLabDataset, ModelLabTrainingBase } from "@/wire/modelLab";
import { Button } from "../ui/Button";
import { cx } from "../ui/cx";
import { SegmentedControl } from "../ui/SegmentedControl";
import { ChangePanel } from "./ChangePanel";
import {
  FACTS_NOTE,
  LENGTH_STOPS,
  PACES,
  RANK_STEPS,
  RECOMMENDED,
  STEP_LIMITS,
  changedKeys,
  fieldNumber,
  fitText,
  lengthStop,
  lengthsText,
  plainNumber,
  readNumber,
  settingValue,
  shortModelName,
  type LastChange,
  type RecipePick,
  type Step,
} from "./labMakeModel";
import { gbText, minutesText } from "./figures";
import { baseMeaning } from "./guidedModel";
import { GOAL_ORDER, GOAL_WORDS } from "./goalWords";
import { MemoryMap } from "./MemoryMap";
import type { Estimate, MemoryMapProps, Recipe, RecipeSetting } from "./recipe";
import { applyGoal } from "./recipeModel";
import { COMPRESSIONS, NAME_LIMIT, RANGES, SETTINGS } from "./recipeSettings";

type Problems = Partial<Record<string, string>>;

type WorkbenchProps = MemoryMapProps & {
  bases: ModelLabTrainingBase[];
  datasets: ModelLabDataset[];
  problems: Problems;
  /** The names of the models made before, so that a suggested name is a free one. */
  takenNames: readonly string[];
  /** The estimate a recipe would have, to show what each model on the list would take. */
  estimateOf: (recipe: Recipe) => Estimate | null;
  last: LastChange | null;
  previous: Estimate | null;
  onUndo: () => void;
  onOpenDatasets: () => void;
  start: ReactNode;
};

/**
 * Everything on one canvas: the recipe as a sentence on the left, the memory map in the middle, and on the right what the
 * picked setting is and what the last change did. On a phone they follow each other in the order of the markup.
 */
export function Workbench(props: WorkbenchProps) {
  const { recipe, change, estimate, size, hardware, active, datasets, last, previous, onUndo, start } = props;
  const [pick, setPick] = useState<RecipePick | null>(null);
  const startRef = useRef<HTMLDivElement>(null);
  const fit = fitText(estimate);
  return (
    <div className="lb-bench">
      <RecipeCard {...props} onPick={setPick} />
      <ChangePanel recipe={recipe} datasets={datasets} pick={pick} last={last} estimate={estimate} previous={previous} onUndo={onUndo} />
      <div className="lb-middle">
        <MemoryMap recipe={recipe} change={change} estimate={estimate} size={size} hardware={hardware} active={active} />
      </div>
      <div ref={startRef} className="lb-bench-start">
        {start}
      </div>
      <div className="lb-bottom">
        <p className="lb-sm">
          <strong>{fit.short}</strong>
          {estimate && (
            <>
              <br />
              <span className="lb-mu">
                {gbText(estimate.totalGb)}
                {estimate.cardGb !== null && ` of ${plainNumber(estimate.cardGb)} GB`}, {minutesText(estimate.minutes)}
              </span>
            </>
          )}
        </p>
        <Button className="lb-btn" onClick={() => startRef.current?.scrollIntoView({ block: "start" })}>
          Go to Start
        </Button>
      </div>
    </div>
  );
}

/** The editors that open under the recipe's sentence. */
type EditorId = "base" | "goal" | "dataset" | "time" | "pace" | "length" | "copy" | "name" | "expert";

/** What the change panel explains when an editor opens. */
const FIRST_PICK: Record<EditorId, RecipePick> = {
  base: "base",
  goal: "goal",
  dataset: "dataset",
  time: "epochs",
  pace: "learningRate",
  length: "maxSeqLength",
  copy: "includeBaseline",
  name: "name",
  expert: "loraRank",
};

function RecipeCard({
  recipe,
  change,
  estimate,
  bases,
  datasets,
  problems,
  takenNames,
  estimateOf,
  onOpenDatasets,
  onPick,
}: WorkbenchProps & { onPick: (pick: RecipePick) => void }) {
  const ids = useId();
  const [open, setOpen] = useState<EditorId | null>(null);
  const opener = useRef<HTMLButtonElement | null>(null);

  const dataset = datasets.find((entry) => entry.id === recipe.datasetId);
  const goal = recipe.goal ? GOAL_WORDS[recipe.goal] : undefined;
  const pace = settingValue("learningRate", recipe);
  const recommended = changedKeys({ ...recipe, ...RECOMMENDED }, recipe).length === 0;

  const editorId = `${ids}-editor`;
  const toggle = (id: EditorId) => {
    if (open === id) {
      setOpen(null);
      return;
    }
    setOpen(id);
    onPick(FIRST_PICK[id]);
  };
  const close = () => {
    setOpen(null);
    opener.current?.focus();
  };

  /** One marked part of the sentence. `what` tells a screen reader which part of the recipe it is. */
  const part = (id: EditorId, what: string, text: string, bad = false) => (
    <button
      type="button"
      className={cx("lb-pick", bad && "lb-pick-bad")}
      aria-expanded={open === id}
      aria-controls={open === id ? editorId : undefined}
      onClick={(event) => {
        opener.current = event.currentTarget;
        toggle(id);
      }}
    >
      {text}
      <span className="lb-sr">{` (${what}${bad ? ", needs attention" : ""})`}</span>
    </button>
  );

  const setting = (id: RecipeSetting) => (
    <SettingControl key={id} setting={id} recipe={recipe} change={change} problem={problems[id]} onPick={() => onPick(id)} />
  );

  const editors: Record<EditorId, () => ReactNode> = {
    base: () => <BaseChoices recipe={recipe} change={change} bases={bases} problems={problems} estimateOf={estimateOf} />,
    goal: () => <GoalChoices recipe={recipe} change={change} bases={bases} takenNames={takenNames} />,
    dataset: () => (
      <DatasetChoices recipe={recipe} change={change} datasets={datasets} lengths={lengthsText(estimate, recipe, dataset)} onOpenDatasets={onOpenDatasets} />
    ),
    time: () => [setting("epochs"), setting("maxSteps")],
    pace: () => setting("learningRate"),
    length: () => (
      <>
        {setting("maxSeqLength")}
        <Hint text={lengthsText(estimate, recipe, dataset)} />
      </>
    ),
    copy: () => setting("includeBaseline"),
    name: () => <NameField recipe={recipe} change={change} problem={problems.name} />,
    expert: () => [setting("loraRank"), setting("batchSize"), setting("compression")],
  };
  /** The open editor, under the line of the sentence that its part is in. */
  const editor = (...here: EditorId[]) =>
    open !== null && here.includes(open) ? (
      <div id={editorId} key={open} className="lb-editor">
        {editors[open]()}
        <Button onClick={close} className="lb-btn lb-self-start">
          Done
        </Button>
      </div>
    ) : null;

  const examples = dataset ? (estimate?.leftOut ? dataset.examples - estimate.leftOut : dataset.examples) : 0;

  return (
    <section className="lb-card lb-recipe" aria-labelledby={`${ids}-title`}>
      <div>
        <h2 id={`${ids}-title`} className="lb-h1">
          Your recipe
        </h2>
        <p className="lb-sm lb-mu">Read it as a sentence. Pick any marked part to change it.</p>
      </div>

      <p className="lb-sentence">
        Teach {part("base", "the starting model", shortModelName(recipe.baseId), Boolean(problems.baseId || problems.stockModel))} to{" "}
        {part("goal", "the goal", goal?.phrase ?? "do something (pick a goal)")} from{" "}
        {part("dataset", "your examples", dataset ? `${plainNumber(examples)} examples` : "examples you still have to pick", dataset === undefined)}.
      </p>
      {editor("base", "goal", "dataset")}

      <p className="lb-sentence">
        Go through them{" "}
        {part("time", "times through the examples", recipe.maxSteps > 0 ? `for ${settingValue("maxSteps", recipe)}` : settingValue("epochs", recipe), Boolean(problems.epochs || problems.maxSteps))}{" "}
        at a {part("pace", "how far each step goes", PACES.some((step) => step.value === recipe.learningRate) ? `${pace} pace` : `pace of ${pace}`, Boolean(problems.learningRate))}
        , and skip any over {part("length", "the longest example", settingValue("maxSeqLength", recipe), Boolean(problems.maxSeqLength))}.
      </p>
      {editor("time", "pace", "length")}

      <p className="lb-sentence">
        {part("copy", "an untouched copy to compare with", recipe.includeBaseline ? "Keep an untouched copy" : "Keep no untouched copy")} and call the result{" "}
        {part("name", "the name of your model", recipe.name === "" ? "(no name yet)" : recipe.name, Boolean(problems.name))}.
      </p>
      {editor("copy", "name")}

      <div className="lb-row">
        <Button
          variant="ghost"
          className="lb-btn lb-btn-link"
          aria-expanded={open === "expert"}
          aria-controls={open === "expert" ? editorId : undefined}
          onClick={(event) => {
            opener.current = event.currentTarget;
            toggle("expert");
          }}
        >
          Settings for experts
        </Button>
        {!recommended && (
          <Button variant="ghost" className="lb-btn lb-btn-link" onClick={() => change(RECOMMENDED)}>
            Recommended values
          </Button>
        )}
      </div>
      {editor("expert")}
    </section>
  );
}

function Hint({ text }: { text: string | null }) {
  return text === null ? null : <p className="lb-sm lb-hint">{text}</p>;
}

function Problem({ id, text }: { id?: string; text: string | undefined }) {
  return text === undefined ? null : (
    <p id={id} className="lb-sm lb-bad">
      {text}
    </p>
  );
}

/* ---- Choices ---- */

/** One choice of a list: a radio button drawn as a card. */
function Choice({ group, checked, onChoose, title, children }: { group: string; checked: boolean; onChoose: () => void; title: ReactNode; children?: ReactNode }) {
  return (
    <label className={cx("lb-choice", checked && "lb-choice-on")}>
      <input type="radio" name={group} checked={checked} onChange={onChoose} />
      <span className="lb-choice-text">
        <strong>{title}</strong>
        {children}
      </span>
    </label>
  );
}

function GoalChoices({ recipe, change, bases, takenNames }: Pick<WorkbenchProps, "recipe" | "change" | "bases" | "takenNames">) {
  const group = useId();
  return (
    <>
      <fieldset className="lb-choices">
        <legend>What should it get better at?</legend>
        {GOAL_ORDER.map((goal) => (
          <Choice key={goal} group={group} checked={recipe.goal === goal} onChoose={() => change(applyGoal(recipe, goal, bases, takenNames))} title={GOAL_WORDS[goal].name}>
            <span className="lb-mu">{GOAL_WORDS[goal].about}</span>
          </Choice>
        ))}
      </fieldset>
      {recipe.goal === "facts" && <p className="lb-note lb-note-warn">{FACTS_NOTE}</p>}
    </>
  );
}

function BaseChoices({ recipe, change, bases, problems, estimateOf }: Pick<WorkbenchProps, "recipe" | "change" | "bases" | "problems" | "estimateOf">) {
  const group = useId();
  const typed = recipe.stockModel !== null;
  return (
    <>
      <fieldset className="lb-choices">
        <legend>Which model do you start from?</legend>
        {bases.map((base) => {
          const patch = { baseId: base.id, stockModel: null };
          const needs = estimateOf({ ...recipe, ...patch });
          return (
            <Choice key={base.id} group={group} checked={!typed && recipe.baseId === base.id} onChoose={() => change(patch)} title={shortModelName(base.id)}>
              <span className="lb-mu">{baseMeaning(base)}</span>
              {needs && (
                <span>
                  {fitText(needs).short}: {gbText(needs.totalGb)}
                  {needs.cardGb !== null && ` of ${plainNumber(needs.cardGb)} GB`}, {minutesText(needs.minutes)} in all{" "}
                  <span className="lb-mu">(estimates)</span>
                </span>
              )}
            </Choice>
          );
        })}
        <Choice group={group} checked={typed} onChoose={() => change({ baseId: "", stockModel: "" })} title="Another model from Hugging Face">
          <span className="lb-mu">For when you know its exact name.</span>
        </Choice>
      </fieldset>
      {typed && <TypedBase recipe={recipe} change={change} problems={problems} />}
    </>
  );
}

/** The two names of a model that is not on the list. */
export function TypedBase({ recipe, change, problems }: { recipe: Recipe; change: (patch: Partial<Recipe>) => void; problems: Problems }) {
  return (
    <div className="lb-fields">
      <TextField
        label="Its name on Hugging Face"
        placeholder="owner/Some-Model-7B"
        value={recipe.baseId}
        problem={recipe.baseId === "" ? undefined : problems.baseId}
        onChange={(value) => change({ baseId: value.trim() })}
      />
      <TextField
        label="The matching Ollama model"
        help="Its chat format is copied."
        placeholder="some-model:7b"
        value={recipe.stockModel ?? ""}
        problem={recipe.stockModel === "" ? undefined : problems.stockModel}
        onChange={(value) => change({ stockModel: value.trim() })}
      />
    </div>
  );
}

function DatasetChoices({
  recipe,
  change,
  datasets,
  lengths,
  onOpenDatasets,
}: Pick<WorkbenchProps, "recipe" | "change" | "datasets" | "onOpenDatasets"> & { lengths: string | null }) {
  const group = useId();
  const picked = datasets.find((dataset) => dataset.id === recipe.datasetId);
  return (
    <>
      {datasets.length === 0 ? (
        <p>You have no examples yet. Add a file or pick saved chats first.</p>
      ) : (
        <fieldset className="lb-choices">
          <legend>Which examples should it learn from?</legend>
          {datasets.map((dataset) => (
            <Choice key={dataset.id} group={group} checked={dataset.id === recipe.datasetId} onChoose={() => change({ datasetId: dataset.id })} title={dataset.name}>
              <span className="lb-mu">{plainNumber(dataset.examples)} examples</span>
            </Choice>
          ))}
        </fieldset>
      )}
      <Hint text={lengths} />
      {picked && picked.examples < 50 && (
        <p className="lb-note lb-note-warn">With fewer than 50 examples the model may change very little, or learn a few of them by heart. 200 or more is better.</p>
      )}
      <Button onClick={onOpenDatasets} icon="plus" className="lb-btn lb-self-start">
        Add examples
      </Button>
    </>
  );
}

/** The name of the model that is made. */
export function NameField({ recipe, change, problem }: { recipe: Recipe; change: (patch: Partial<Recipe>) => void; problem: string | undefined }) {
  return (
    <TextField
      label="Name of your model"
      help={`Small letters, digits, dots, hyphens and underscores, ${NAME_LIMIT} at most.`}
      placeholder="support-tone"
      value={recipe.name}
      problem={recipe.name === "" ? undefined : problem}
      onChange={(name) => change({ name })}
    />
  );
}

function TextField({
  label,
  help,
  placeholder,
  value,
  problem,
  onChange,
}: {
  label: string;
  help?: string;
  placeholder: string;
  value: string;
  problem: string | undefined;
  onChange: (value: string) => void;
}) {
  const id = useId();
  return (
    <div className="lb-field">
      <label htmlFor={id}>{label}</label>
      <input
        id={id}
        className="ui-input lb-input"
        value={value}
        placeholder={placeholder}
        autoComplete="off"
        spellCheck={false}
        aria-invalid={problem ? true : undefined}
        aria-describedby={problem || help ? `${id}-help` : undefined}
        onChange={(event) => onChange(event.target.value)}
      />
      {problem ? <Problem id={`${id}-help`} text={problem} /> : help && <p id={`${id}-help`} className="lb-sm lb-mu">{help}</p>}
    </div>
  );
}

/* ---- Settings ---- */

/** One setting: its name, what it is, and the control for its kind. Touching it shows it in the change panel. */
function SettingControl({
  setting,
  recipe,
  change,
  problem,
  onPick,
}: {
  setting: RecipeSetting;
  recipe: Recipe;
  change: (patch: Partial<Recipe>) => void;
  problem: string | undefined;
  onPick: () => void;
}) {
  const text = SETTINGS[setting];
  const set = (patch: Partial<Recipe>) => {
    onPick();
    change(patch);
  };
  return (
    <div className="lb-setting" onFocusCapture={onPick}>
      <p className="lb-setting-head">
        <strong>{text.name}</strong> <span className="lb-sm lb-mu">{text.term}</span>
      </p>
      <p className="lb-sm lb-mu">{text.about}</p>
      <ControlOf setting={setting} recipe={recipe} set={set} />
      <Problem text={problem} />
    </div>
  );
}

function ControlOf({ setting, recipe, set }: { setting: RecipeSetting; recipe: Recipe; set: (patch: Partial<Recipe>) => void }) {
  const label = SETTINGS[setting].name;
  switch (setting) {
    case "epochs":
      return (
        <Slider label={label} min={RANGES.epochs.min} max={RANGES.epochs.max} value={recipe.epochs} text={settingValue("epochs", recipe)} onChange={(epochs) => set({ epochs })} />
      );
    case "batchSize":
      return (
        <Slider
          label={label}
          min={RANGES.batchSize.min}
          max={RANGES.batchSize.max}
          value={recipe.batchSize}
          text={settingValue("batchSize", recipe)}
          onChange={(batchSize) => set({ batchSize })}
        />
      );
    case "maxSeqLength":
      return (
        <>
          <Slider
            label={label}
            min={0}
            max={LENGTH_STOPS.length - 1}
            value={lengthStop(recipe.maxSeqLength)}
            text={settingValue("maxSeqLength", recipe)}
            onChange={(stop) => set({ maxSeqLength: LENGTH_STOPS[stop] })}
          />
          <Exact label={`${label}, exact number of tokens`} value={recipe.maxSeqLength} onChange={(maxSeqLength) => set({ maxSeqLength })} />
        </>
      );
    case "maxSteps":
      return (
        <>
          <Steps label={label} steps={STEP_LIMITS} value={recipe.maxSteps} onChange={(maxSteps) => set({ maxSteps })} />
          <Exact label={`${label}, exact number of steps`} value={recipe.maxSteps} onChange={(maxSteps) => set({ maxSteps })} />
        </>
      );
    case "learningRate":
      return (
        <>
          <Steps label={label} steps={PACES} value={recipe.learningRate} onChange={(learningRate) => set({ learningRate })} />
          <Exact label={`${label}, exact value`} value={recipe.learningRate} onChange={(learningRate) => set({ learningRate })} />
        </>
      );
    case "loraRank":
      return <Steps label={label} steps={RANK_STEPS} value={recipe.loraRank} onChange={(loraRank) => set({ loraRank })} />;
    case "compression":
      return (
        <Steps
          label={label}
          steps={COMPRESSIONS.map((entry) => ({ value: entry.id, name: entry.name, detail: entry.id.toUpperCase() }))}
          value={recipe.compression}
          onChange={(compression) => set({ compression })}
        />
      );
    case "includeBaseline":
      return (
        <Steps
          label={label}
          steps={[
            { value: true, name: "Yes" },
            { value: false, name: "No" },
          ]}
          value={recipe.includeBaseline}
          onChange={(includeBaseline) => set({ includeBaseline })}
        />
      );
  }
}

function Slider({ label, min, max, value, text, onChange }: { label: string; min: number; max: number; value: number; text: string; onChange: (value: number) => void }) {
  return (
    <div className="lb-slider">
      <input type="range" min={min} max={max} step={1} value={value} aria-label={label} aria-valuetext={text} onChange={(event) => onChange(Number(event.target.value))} />
      <output>{text}</output>
    </div>
  );
}

/** A few named values side by side. None is pressed when the value was typed and is not one of them. */
function Steps<T extends string | number | boolean>({ label, steps, value, onChange }: { label: string; steps: readonly Step<T>[]; value: T; onChange: (value: T) => void }) {
  return (
    <SegmentedControl
      label={label}
      className="lb-steps"
      value={String(value)}
      options={steps.map((step) => ({ value: String(step.value), label: step.name, title: step.detail }))}
      onChange={(picked) => {
        const step = steps.find((entry) => String(entry.value) === picked);
        if (step) onChange(step.value);
      }}
    />
  );
}

/**
 * A box for a value between the named ones. Text that is not a number changes nothing: the box says so, and leaving it
 * puts the value in use back.
 */
function Exact({ label, value, onChange }: { label: string; value: number; onChange: (value: number) => void }) {
  const id = useId();
  const [text, setText] = useState(fieldNumber(value));
  const typed = readNumber(text);
  // The value changed elsewhere (a step, the slider, undo): the box follows, unless it already says the same.
  useEffect(() => setText((held) => (readNumber(held) === value ? held : fieldNumber(value))), [value]);
  return (
    <details className="lb-exact">
      <summary>Type an exact value</summary>
      <input
        id={id}
        className="ui-input lb-input"
        inputMode="decimal"
        aria-label={label}
        value={text}
        aria-invalid={typed === null ? true : undefined}
        aria-describedby={typed === null ? `${id}-help` : undefined}
        onChange={(event) => {
          setText(event.target.value);
          const next = readNumber(event.target.value);
          if (next !== null) onChange(next);
        }}
        onBlur={() => setText(fieldNumber(value))}
      />
      {typed === null && <Problem id={`${id}-help`} text={`That is not a number. ${plainNumber(value)} is still used.`} />}
    </details>
  );
}
