"use client";

import { useEffect, useRef, useState, type ReactNode } from "react";
import type { ModelLabDataset, ModelLabTrainingBase } from "@/wire/modelLab";
import { Button } from "../ui/Button";
import { cx } from "../ui/cx";
import { Icon } from "../ui/icons";
import { GuidedEstimate } from "./GuidedEstimate";
import { CheckStep, ExamplesStep, GoalStep, HardStep, ModelStep, type GuidedStep, type StepProps } from "./GuidedSteps";
import { GOAL_WORDS } from "./goalWords";
import { baseName, STRENGTH_WORDS } from "./guidedModel";
import { RECOMMENDED } from "./labMakeModel";
import type { Recipe, RecipeViewProps } from "./recipe";
import { recipeProblems, strengthOf } from "./recipeModel";
import "./labGuided.css";

export type GuidedPathProps = RecipeViewProps & {
  bases: ModelLabTrainingBase[];
  datasets: ModelLabDataset[];
  /** The length of every example of the picked dataset in tokens; null while it is not known. */
  lengths: number[] | null;
  onOpenDatasets: () => void;
  /** What starts the job; it closes the last step. */
  start: ReactNode;
  /** Names that are in use, so that a suggested one is free. */
  takenNames?: readonly string[];
};

type StepText = { id: GuidedStep; title: string; question: string; lead: string; fields: readonly (keyof Recipe)[] };

/** The questions in order, with the fields each one decides. */
const STEPS: readonly StepText[] = [
  {
    id: "goal",
    title: "Your goal",
    question: "What should your model learn?",
    lead: "You start from a model that already knows a lot, and show it examples of what you want.",
    fields: [],
  },
  {
    id: "model",
    title: "Starting model",
    question: "Which model do you start from?",
    lead: "A bigger model understands more. A smaller one learns and answers faster.",
    fields: ["baseId", "stockModel"],
  },
  {
    id: "examples",
    title: "Your examples",
    question: "Which examples should it learn from?",
    lead: "Each one is a question with the answer you wish it had given. Good examples matter more than any setting.",
    fields: ["datasetId"],
  },
  {
    id: "hard",
    title: "How hard it learns",
    question: "How hard should it learn?",
    lead: "More is not always better. If it learns too hard, it only repeats your examples.",
    fields: ["epochs", "maxSteps", "learningRate", "maxSeqLength", "loraRank", "batchSize", "compression"],
  },
  {
    id: "check",
    title: "Check and start",
    question: "Ready to start?",
    lead: "Read it through once. You can still change every part.",
    fields: ["name"],
  },
];

/** The settings the strength does not cover: another value here also means that somebody has begun. */
const CHECKED = ["maxSeqLength", "batchSize", "compression", "includeBaseline"] as const;

/** Where the person was, so that a look at another view of the recipe does not send them back to the first question. */
let lastPlace = { step: 0, seen: 0 };

/** For a recipe that was filled in elsewhere: the guided view opens at its last step the next time it is made. */
export function openAtCheck() {
  lastPlace = { step: STEPS.length - 1, seen: STEPS.length - 1 };
}

/** The guided view: the recipe as five questions, one at a time, with the way there and the estimate always in sight. */
export function GuidedPath({ recipe, change, estimate, bases, datasets, lengths, onOpenDatasets, start, takenNames = [] }: GuidedPathProps) {
  // A model or settings picked in another view count as a start too: the goal is then no longer needed to go on.
  const begun =
    recipe.goal !== null ||
    recipe.stockModel !== null ||
    recipe.name.trim() !== "" ||
    recipe.baseId !== (bases[0]?.id ?? "") ||
    strengthOf(recipe) !== "normal" ||
    CHECKED.some((setting) => recipe[setting] !== RECOMMENDED[setting]);
  const [place, setPlace] = useState(() => (begun ? lastPlace : { step: 0, seen: 0 }));
  const [typedBase, keepTypedBase] = useState({ baseId: "", stockModel: "" });
  const heading = useRef<HTMLHeadingElement>(null);
  const moved = useRef(false);

  const goTo = (step: number) => {
    lastPlace = { step, seen: Math.max(place.seen, step) };
    moved.current = step !== place.step;
    setPlace(lastPlace);
  };

  useEffect(() => {
    if (!moved.current) return;
    moved.current = false;
    heading.current?.focus();
  }, [place.step]);

  const problems = recipeProblems(recipe, bases, datasets);
  const step = STEPS[place.step];
  const next = STEPS[place.step + 1];
  const canGoOn = place.step > 0 || begun;
  const props: StepProps = {
    recipe,
    change,
    estimate,
    bases,
    datasets,
    lengths,
    problems,
    onOpenDatasets,
    start,
    takenNames,
    begun,
    typedBase,
    keepTypedBase,
    goTo: (id) => goTo(STEPS.findIndex((entry) => entry.id === id)),
  };

  return (
    <div className="lg-guide">
      <Trail place={place} begun={begun} answers={answersOf(recipe, bases, datasets)} open={(entry) => entry.fields.some((field) => problems[field])} onPick={goTo} />
      <section className="lg-step" key={step.id} aria-labelledby="lg-question">
        <div>
          <p className="lg-count">
            Step {place.step + 1} of {STEPS.length}
          </p>
          <h2 id="lg-question" className="lg-question" ref={heading} tabIndex={-1}>
            {step.question}
          </h2>
          <p className="lg-lead">{step.lead}</p>
        </div>
        <StepBody id={step.id} {...props} />
      </section>
      <div className="lg-foot">
        <GuidedEstimate estimate={estimate} missingChoice={STEPS.slice(1, 3).some((entry) => entry.fields.some((field) => problems[field]))} />
        <div className="lg-nav">
          {place.step > 0 && <Button onClick={() => goTo(place.step - 1)}>Back</Button>}
          {next && (
            <Button variant="primary" disabled={!canGoOn} aria-describedby={canGoOn ? undefined : "lg-nav-hint"} onClick={() => goTo(place.step + 1)}>
              {step.id === "goal" && recipe.goal === "facts" ? "Go on anyway" : "Next"}
              <Icon name="chevronRight" />
            </Button>
          )}
          {!canGoOn && (
            <p id="lg-nav-hint" className="lg-small">
              Pick a goal to go on.
            </p>
          )}
        </div>
      </div>
    </div>
  );
}

function StepBody({ id, ...props }: StepProps & { id: GuidedStep }) {
  if (id === "goal") return <GoalStep {...props} />;
  if (id === "model") return <ModelStep {...props} />;
  if (id === "examples") return <ExamplesStep {...props} />;
  if (id === "hard") return <HardStep {...props} />;
  return <CheckStep {...props} />;
}

/** What was answered to each question, in a few words. */
function answersOf(recipe: Recipe, bases: ModelLabTrainingBase[], datasets: ModelLabDataset[]): Record<GuidedStep, string> {
  const strength = strengthOf(recipe);
  return {
    goal: recipe.goal ? GOAL_WORDS[recipe.goal].name : "Left open",
    model: baseName(recipe.baseId) || "Not picked yet",
    examples: datasets.find((dataset) => dataset.id === recipe.datasetId)?.name ?? "Not picked yet",
    hard: strength ? STRENGTH_WORDS[strength].name : "Your own settings",
    check: recipe.name.trim(),
  };
}

/** The way through the questions. Steps that were reached can be opened again; on a narrow screen the list folds away. */
function Trail({
  place,
  begun,
  answers,
  open,
  onPick,
}: {
  place: { step: number; seen: number };
  begun: boolean;
  answers: Record<GuidedStep, string>;
  open: (step: StepText) => boolean;
  onPick: (step: number) => void;
}) {
  const [unfolded, setUnfolded] = useState(false);
  const pick = (index: number) => {
    setUnfolded(false);
    onPick(index);
  };
  return (
    <nav className="lg-trail" aria-label="Steps">
      <button type="button" className="lg-trail-fold" aria-expanded={unfolded} aria-controls="lg-trail-list" onClick={() => setUnfolded(!unfolded)}>
        <span className="lg-trail-marks" aria-hidden="true">
          {STEPS.map((entry, index) => (
            <span key={entry.id} className={cx(index < place.step && "lg-mark-past", index === place.step && "lg-mark-here")} />
          ))}
        </span>
        All steps
        <Icon name="chevronDown" />
      </button>
      <ol id="lg-trail-list" className={cx(!unfolded && "lg-trail-folded")}>
        {STEPS.map((entry, index) => {
          const here = index === place.step;
          const reached = index <= place.seen && (index === 0 || begun);
          const missing = reached && !here && open(entry);
          const past = reached && !here && !missing;
          return (
            <li key={entry.id} className={cx(here && "lg-here", past && "lg-past", missing && "lg-missing")}>
              <button type="button" disabled={!reached} aria-current={here ? "step" : undefined} onClick={() => pick(index)}>
                <span className="lg-dot" aria-hidden="true">
                  {past ? <Icon name="check" size={13} /> : missing ? "!" : index + 1}
                </span>
                <span>
                  {entry.title}
                  {reached && !here && <small>{missing ? "Needs your answer" : answers[entry.id]}</small>}
                </span>
              </button>
            </li>
          );
        })}
      </ol>
    </nav>
  );
}
