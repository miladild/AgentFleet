import { useId, useState, type ReactNode } from "react";
import type { ModelLabTrainingBase } from "@/wire/modelLab";
import { Pill } from "../ui/Badge";
import { Button } from "../ui/Button";
import { cx } from "../ui/cx";
import { Icon, type IconName } from "../ui/icons";
import { focusWhenGone } from "./focusWhenGone";
import { minutesText } from "./figures";
import { GOAL_ORDER, GOAL_WORDS } from "./goalWords";
import type { GuidedPathProps } from "./GuidedPath";
import { ExactSettings } from "./GuidedSettings";
import { baseMeaning, baseName, countLeftOut, lengthGroups, limitForAll, roomIdeas, STRENGTH_WORDS, type LengthGroup } from "./guidedModel";
import { applyGoal, baseForGoal, freeName, STRENGTHS, strengthOf, type Strength } from "./recipeModel";
import { COMPRESSIONS, SETTINGS } from "./recipeSettings";

export type GuidedStep = "goal" | "model" | "examples" | "hard" | "check";

export type StepProps = Required<GuidedPathProps> & {
  /** What stands in the way of a start, by field of the recipe. */
  problems: Partial<Record<string, string>>;
  /** Whether the recipe holds choices of the person, made here or in another view. */
  begun: boolean;
  goTo: (step: GuidedStep) => void;
  /** The names typed for a model from elsewhere, kept while a listed one is tried, so that going back to them loses nothing. */
  typedBase: TypedBase;
  keepTypedBase: (typed: TypedBase) => void;
};

export type TypedBase = { baseId: string; stockModel: string };

/** Below this many examples a model often changes very little. */
const FEW_EXAMPLES = 50;

export function GoalStep({ recipe, change, bases, takenNames, begun }: StepProps) {
  const pick = (goal: (typeof GOAL_ORDER)[number]) => change(applyGoal(recipe, goal, bases, takenNames));
  return (
    <>
      {begun && recipe.goal === null && (
        <Note icon="help" title="You have already made choices in another view.">
          Picking a goal sets the starting model and how hard it learns again. You can also go on with what you have.
        </Note>
      )}
      <Choices label="Goal">
        {GOAL_ORDER.map((goal) => (
          <Choice key={goal} group="goal" checked={recipe.goal === goal} onPick={() => pick(goal)} title={GOAL_WORDS[goal].name} about={GOAL_WORDS[goal].about} />
        ))}
      </Choices>
      <div role="status" className="lg-stack">
        {recipe.goal === "facts" && <FactsNote onTone={() => pick("tone")} />}
        {recipe.goal !== null && recipe.goal !== "facts" && (
          <Note icon="checkCircle" tone="good" title={GOAL_WORDS[recipe.goal].meaning}>
            {`The next steps are filled in to suit this: ${baseName(recipe.baseId)}, ${strengthName(strengthOf(recipe))} learning. You can change all of it.`}
          </Note>
        )}
      </div>
    </>
  );
}

function FactsNote({ onTone }: { onTone: () => void }) {
  return (
    <Note icon="alert" tone="warn" title="Teaching changes how a model answers, not what it reliably knows.">
      <p>It mixes up facts it was taught, and gives a wrong one as surely as a right one. When a document changes, you would have to teach it again.</p>
      <p>
        <strong>What works better:</strong> give a normal model the document, or the part that matters, together with your question. It then reads the fact
        instead of remembering it.
      </p>
      <p>If you want both, teach the way of answering here, and still give it the documents.</p>
      <Button onClick={onTone}>Teach the way of answering instead</Button>
    </Note>
  );
}

export function ModelStep(props: StepProps) {
  const { recipe, change, bases, problems, typedBase, keepTypedBase } = props;
  const typing = recipe.stockModel !== null;
  const suggested = recipe.goal ? baseForGoal(recipe.goal, bases) : null;

  const pickListed = (base: ModelLabTrainingBase) => {
    if (recipe.stockModel !== null) keepTypedBase({ baseId: recipe.baseId, stockModel: recipe.stockModel });
    change({ baseId: base.id, stockModel: null });
  };
  return (
    <>
      <Choices label="Starting model">
        {bases.map((base) => (
          <Choice
            key={base.id}
            group="base"
            checked={!typing && recipe.baseId === base.id}
            onPick={() => pickListed(base)}
            title={baseName(base.id)}
            mark={base === suggested ? "Suggested for your goal" : undefined}
            about={baseMeaning(base)}
          />
        ))}
        <Choice
          group="base"
          checked={typing}
          onPick={() => change(typedBase)}
          title="Another model from Hugging Face"
          about="For when you know its exact name. The lab cannot tell beforehand whether it fits."
        />
      </Choices>
      {typing && (
        <div className="lg-box lg-stack">
          <TextField
            label="Its name on Hugging Face"
            help="Such as owner/Some-Model-7B."
            value={recipe.baseId}
            problem={recipe.baseId.trim() === "" ? undefined : problems.baseId}
            onType={(baseId) => change({ baseId })}
          />
          <TextField
            label="The matching Ollama model"
            help="Such as qwen3:8b. Its way of writing a chat is copied, so it must be the same model family."
            value={recipe.stockModel ?? ""}
            problem={recipe.stockModel?.trim() === "" ? undefined : problems.stockModel}
            onType={(stockModel) => change({ stockModel })}
          />
        </div>
      )}
      <MakeRoom {...props} />
    </>
  );
}

export function ExamplesStep({ recipe, change, datasets, lengths, onOpenDatasets }: StepProps) {
  const picked = datasets.find((dataset) => dataset.id === recipe.datasetId);
  if (datasets.length === 0) {
    return (
      <Note icon="file" title="You have no examples yet.">
        <p>Make a set from a file or from chats you saved. Your other answers stay as they are.</p>
        <Button variant="primary" onClick={onOpenDatasets}>
          Make a set of examples
        </Button>
      </Note>
    );
  }
  return (
    <>
      <Choices label="Examples">
        {datasets.map((dataset) => (
          <Choice
            key={dataset.id}
            group="dataset"
            checked={dataset === picked}
            onPick={() => change({ datasetId: dataset.id })}
            title={dataset.name}
            about={countText(dataset.examples)}
          />
        ))}
      </Choices>
      <div>
        <Button onClick={onOpenDatasets}>Add or edit examples</Button>
      </div>
      {picked && (
        <>
          <UsableExamples count={picked.examples - (lengths ? countLeftOut(lengths, recipe.maxSeqLength) : 0)} />
          {lengths === null ? (
            <p className="lg-small">How long these examples are is not known yet, so it is not clear whether any are left out.</p>
          ) : (
            lengths.length > 0 && <Lengths lengths={lengths} limit={recipe.maxSeqLength} onLimit={(maxSeqLength) => change({ maxSeqLength })} />
          )}
        </>
      )}
    </>
  );
}

function UsableExamples({ count }: { count: number }) {
  if (count <= 0) {
    return (
      <Note icon="crossCircle" tone="bad" title="No usable examples: every one is longer than allowed.">
        Allow longer examples, or pick another set.
      </Note>
    );
  }
  if (count < FEW_EXAMPLES) {
    return (
      <Note icon="alert" tone="warn" title={`Only ${count} usable ${count === 1 ? "example" : "examples"}.`}>
        {`With fewer than ${FEW_EXAMPLES} the model may change very little, or learn a few of them by heart. 200 or more is better.`}
      </Note>
    );
  }
  return (
    <Note icon="checkCircle" tone="good" title={`${count.toLocaleString("en-US")} usable examples.`}>
      Enough for a change you can notice. More examples make learning longer, not heavier on memory.
    </Note>
  );
}

/** How long the examples are, as bars, and how many are left out with the present limit. */
function Lengths({ lengths, limit, onLimit }: { lengths: number[]; limit: number; onLimit: (limit: number) => void }) {
  const groups = lengthGroups(lengths, limit);
  const tallest = Math.max(...groups.map((group) => group.count));
  const leftOut = countLeftOut(lengths, limit);
  const all = limitForAll(lengths, limit);
  return (
    <figure className="lg-stack lg-lengths">
      <figcaption>
        <h3 className="lg-strong">How long your examples are</h3>
        <p className="lg-small">Counted in tokens, a guess at four letters each. 1,000 tokens are about 750 English words.</p>
      </figcaption>
      <div className="lg-bars" aria-hidden="true">
        {groups.map((group) => (
          <LengthBar key={group.upTo ?? "longer"} group={group} tallest={tallest} />
        ))}
      </div>
      <ul className="ml-sr-only">
        {groups.map((group) => (
          <li key={group.upTo ?? "longer"}>{groupText(group)}</li>
        ))}
      </ul>
      <p role="status">
        {leftOut === 0
          ? `All of them take part: none is longer than ${limit.toLocaleString("en-US")} tokens.`
          : `${leftOut.toLocaleString("en-US")} of ${lengths.length.toLocaleString("en-US")} are left out completely, because they are longer than ${limit.toLocaleString("en-US")} tokens (the striped part).`}
      </p>
      {all && (
        <div className="lg-row">
          <Button onClick={() => onLimit(all.limit)}>Allow up to {all.limit.toLocaleString("en-US")} tokens</Button>
          <span className="lg-small">
            {all.leftOut === 0 ? "Then all of them take part." : `Then only ${all.leftOut} ${all.leftOut === 1 ? "is" : "are"} left out.`} It needs more graphics memory.
          </span>
        </div>
      )}
    </figure>
  );
}

function LengthBar({ group, tallest }: { group: LengthGroup; tallest: number }) {
  const share = (count: number) => `${(count / tallest) * 100}%`;
  return (
    <div className="lg-bar">
      <span>{group.count.toLocaleString("en-US")}</span>
      <div className="lg-bar-space">
        <div className="lg-bar-out" style={{ height: share(group.leftOut) }} />
        <div className="lg-bar-in" style={{ height: share(group.count - group.leftOut) }} />
      </div>
      <span className="lg-small">{group.upTo === null ? "longer" : `to ${group.upTo >= 1024 ? `${group.upTo / 1024}K` : group.upTo}`}</span>
    </div>
  );
}

function groupText({ upTo, count, leftOut }: LengthGroup): string {
  const size = upTo === null ? "Longer than any limit" : `Up to ${upTo.toLocaleString("en-US")} tokens`;
  return `${size}: ${countText(count)}${leftOut > 0 ? `, ${leftOut} left out` : ""}.`;
}

export function HardStep(props: StepProps) {
  const { recipe, change } = props;
  const strength = strengthOf(recipe);
  const baselineId = useId();
  // Somebody who set them by hand comes back to see them.
  const [exact, setExact] = useState(strength === null);
  return (
    <>
      <Choices label="How hard it learns">
        {(Object.keys(STRENGTHS) as Strength[]).map((name) => (
          <Choice
            key={name}
            group="strength"
            checked={strength === name}
            onPick={() => change(STRENGTHS[name])}
            title={STRENGTH_WORDS[name].name}
            mark={name === "normal" ? "Right for most" : undefined}
            about={STRENGTH_WORDS[name].about}
            cost={STRENGTH_WORDS[name].cost}
          />
        ))}
      </Choices>
      {strength === null && (
        <Note icon="gear" title="You use your own settings.">
          Picking one of the three replaces how often, how far and with how much room it learns.
        </Note>
      )}
      <MakeRoom {...props} />
      <div className="lg-box lg-tick">
        <input
          id={baselineId}
          type="checkbox"
          checked={recipe.includeBaseline}
          aria-describedby={`${baselineId}-about`}
          onChange={(event) => change({ includeBaseline: event.target.checked })}
        />
        <div>
          <label htmlFor={baselineId} className="lg-strong">
            {SETTINGS.includeBaseline.name}
          </label>
          <p id={`${baselineId}-about`} className="lg-small">
            {SETTINGS.includeBaseline.about} {recipe.includeBaseline ? SETTINGS.includeBaseline.more : SETTINGS.includeBaseline.less}
          </p>
        </div>
      </div>
      <details className="lg-exact" open={exact} onToggle={(event) => setExact(event.currentTarget.open)}>
        <summary>Show the exact settings</summary>
        <ExactSettings recipe={recipe} change={change} />
      </details>
    </>
  );
}

export function CheckStep(props: StepProps) {
  const { recipe, change, estimate, bases, datasets, lengths, problems, goTo, start } = props;
  const strength = strengthOf(recipe);
  const dataset = datasets.find((entry) => entry.id === recipe.datasetId);
  const leftOut = lengths ? countLeftOut(lengths, recipe.maxSeqLength) : 0;
  const nameFix = freeName(recipe.name, []);
  const file = COMPRESSIONS.find((entry) => entry.id === recipe.compression)?.name.toLowerCase() ?? "unknown";
  return (
    <>
      <div className="lg-stack">
        <TextField
          label="Name of your model"
          help={problems.name ? "" : `It will appear as lab-${recipe.name.trim()}.`}
          value={recipe.name}
          problem={problems.name}
          onType={(name) => change({ name })}
        />
        {problems.name && recipe.name.trim() !== "" && (
          <div>
            <Button size="sm" onClick={() => change({ name: nameFix })}>
              Use {nameFix}
            </Button>
          </div>
        )}
      </div>
      <dl className="lg-summary">
        <SummaryRow title="It learns to" part="your goal" onChange={() => goTo("goal")}>
          {recipe.goal ? GOAL_WORDS[recipe.goal].name : "You left this open"}
        </SummaryRow>
        <SummaryRow title="It starts from" part="the starting model" problem={problems.baseId ?? problems.stockModel} onChange={() => goTo("model")}>
          {baseName(recipe.baseId)}
        </SummaryRow>
        <SummaryRow
          title="It learns from"
          part="the examples"
          problem={problems.datasetId ?? (dataset && lengths && leftOut === lengths.length ? "Every example is longer than allowed." : undefined)}
          onChange={() => goTo("examples")}
        >
          {dataset?.name}, {countText((dataset?.examples ?? 0) - leftOut)}
          {leftOut > 0 && <small>{leftOut.toLocaleString("en-US")} more are too long and left out</small>}
        </SummaryRow>
        <SummaryRow title="How hard it learns" part="how hard it learns" problem={settingsProblem(problems)} onChange={() => goTo("hard")}>
          {strength ? STRENGTH_WORDS[strength].name : "Your own settings"}, {recipe.epochs === 1 ? "once" : `${recipe.epochs} times`} through the examples
          {recipe.maxSteps > 0 && <small>Stops after {recipe.maxSteps.toLocaleString("en-US")} steps</small>}
        </SummaryRow>
        <SummaryRow title="You get" part="what you get" onChange={() => goTo("hard")}>
          A finished model with a {file} file{recipe.includeBaseline ? ", and an untouched copy to compare it with" : ", without a copy to compare it with"}
        </SummaryRow>
      </dl>
      {recipe.goal === "facts" && (
        <Note icon="alert" tone="warn" title="It will not reliably know your facts.">
          Give it the documents with each question all the same.
        </Note>
      )}
      <MakeRoom {...props} />
      <div>{start}</div>
    </>
  );
}

function settingsProblem(problems: StepProps["problems"]): string | undefined {
  const setting = (Object.keys(SETTINGS) as (keyof typeof SETTINGS)[]).find((name) => problems[name]);
  return setting && `${SETTINGS[setting].name}: ${problems[setting]}`;
}

/** One line of the summary, with the way back to the question that decides it. */
function SummaryRow({ title, part, problem, onChange, children }: { title: string; part: string; problem?: string; onChange: () => void; children: ReactNode }) {
  return (
    <div>
      <dt>{title}</dt>
      <dd>
        {problem ? (
          <span className="lg-problem">
            <Icon name="alert" size={14} /> {problem}
          </span>
        ) : (
          children
        )}
      </dd>
      <dd className="lg-summary-change">
        <Button size="sm" aria-label={`Change ${part}`} onClick={onChange}>
          Change
        </Button>
      </dd>
    </div>
  );
}

/** Ways to need less graphics memory, shown only while the recipe is tight or too large. */
function MakeRoom({ recipe, change, estimate, bases, lengths }: StepProps) {
  if (estimate?.copyTooBig && estimate.verdict === "fits")
    return (
      <Note icon="alert" tone="warn" title="The untouched copy may not fit on the graphics card.">
        <p>It is made first, so a failure there stops the whole job. Without it your model is still made, but this page cannot compare the two.</p>
        <Button
          onClick={() => {
            change({ includeBaseline: false });
            focusWhenGone("lg-question");
          }}
        >
          Leave the copy out
        </Button>
      </Note>
    );
  if (estimate === null || (estimate.verdict !== "tight" && estimate.verdict !== "too-big")) return null;
  const tooBig = estimate.verdict === "too-big";
  const ideas = roomIdeas(recipe, bases, lengths);
  return (
    <Note icon={tooBig ? "crossCircle" : "alert"} tone={tooBig ? "bad" : "warn"} title={tooBig ? "This will probably not fit on the graphics card." : "This is a tight fit."}>
      <p>
        {tooBig ? "Learning would stop because the memory runs out." : "It can fail when another program uses the graphics card."}{" "}
        {ideas.length > 0 ? "Pick a way to make room:" : "There is nothing left to make smaller here, so only a smaller model would help."}
      </p>
      {ideas.length > 0 && (
        <ul className="lg-ideas">
          {ideas.map((idea) => (
            <li key={idea.text}>
              <Button
                onClick={() => {
                  change(idea.patch);
                  focusWhenGone("lg-question");
                }}
              >
                {idea.text}
              </Button>
              <span className="lg-small">{idea.cost}</span>
            </li>
          ))}
        </ul>
      )}
    </Note>
  );
}

function strengthName(strength: Strength | null): string {
  return strength ? STRENGTH_WORDS[strength].name.toLowerCase() : "your own way of";
}

function countText(count: number): string {
  return `${count.toLocaleString("en-US")} ${count === 1 ? "example" : "examples"}`;
}

function Choices({ label, children }: { label: string; children: ReactNode }) {
  return (
    <fieldset className="lg-choices">
      <legend className="ml-sr-only">{label}</legend>
      {children}
    </fieldset>
  );
}

function Choice({
  group,
  checked,
  onPick,
  title,
  mark,
  about,
  cost,
}: {
  group: string;
  checked: boolean;
  onPick: () => void;
  title: string;
  mark?: string;
  about: string;
  cost?: string;
}) {
  return (
    <label className={cx("lg-choice", checked && "lg-choice-picked")}>
      <input type="radio" name={`lg-${group}`} checked={checked} onChange={onPick} />
      <span>
        <span className="lg-choice-title">
          <span className="lg-strong">{title}</span>
          {mark && <Pill tone="blue">{mark}</Pill>}
        </span>
        <span className="lg-choice-about">{about}</span>
        {cost && <span className="lg-small">{cost}</span>}
      </span>
    </label>
  );
}

function Note({ icon, tone, title, children }: { icon: IconName; tone?: "good" | "warn" | "bad"; title: string; children: ReactNode }) {
  return (
    <div className={cx("lg-note", tone && `lg-note-${tone}`)}>
      <Icon name={icon} size={18} />
      <div className="lg-note-body">
        <p className="lg-strong lg-note-title">{title}</p>
        {typeof children === "string" ? <p>{children}</p> : children}
      </div>
    </div>
  );
}

function TextField({ label, help, value, problem, onType }: { label: string; help: string; value: string; problem?: string; onType: (text: string) => void }) {
  const id = useId();
  return (
    <div className="lg-field">
      <label htmlFor={id} className="lg-strong">
        {label}
      </label>
      <input
        id={id}
        className="ui-input lg-text"
        value={value}
        autoComplete="off"
        spellCheck={false}
        aria-invalid={problem !== undefined}
        aria-describedby={`${id}-help`}
        onChange={(event) => onType(event.target.value)}
      />
      <p id={`${id}-help`} className={cx("lg-small", problem && "lg-problem")}>
        {problem ?? help}
      </p>
    </div>
  );
}
