"use client";

import type { ModelLabDataset } from "@/wire/modelLab";
import { Button } from "../ui/Button";
import { cx } from "../ui/cx";
import { focusWhenGone } from "./focusWhenGone";
import {
  CHOICES,
  changeSubject,
  describeChange,
  direction,
  effects,
  fitText,
  isSetting,
  type Effect,
  type LastChange,
  type RecipePick,
} from "./labMakeModel";
import type { Estimate, Recipe } from "./recipe";
import { SETTINGS } from "./recipeSettings";

/**
 * The right side of the workbench: what the picked setting is and what more and less of it do, then what the last change
 * did to memory, time and disk, with a way back. Before the first change it shows the figures as they are.
 */
export function ChangePanel({
  recipe,
  datasets,
  pick,
  last,
  estimate,
  previous,
  onUndo,
}: {
  recipe: Recipe;
  datasets: ModelLabDataset[];
  pick: RecipePick | null;
  last: LastChange | null;
  estimate: Estimate | null;
  /** The estimate from before the last change. */
  previous: Estimate | null;
  onUndo: () => void;
}) {
  return (
    <aside className="lb-change" aria-label="What this changes">
      <About pick={pick ?? (last ? changeSubject(last.keys) : null)} last={last} recipe={recipe} />
      <LastChangeCard recipe={recipe} datasets={datasets} last={last} estimate={estimate} previous={previous} onUndo={onUndo} />
    </aside>
  );
}

/** The picked setting or choice in plain words. The side the last change went to is marked. */
function About({ pick, last, recipe }: { pick: RecipePick | null; last: LastChange | null; recipe: Recipe }) {
  if (pick === null) {
    return (
      <section className="lb-card">
        <h2 className="lb-h2">What your choices mean</h2>
        <p className="lb-mu">Pick a marked part of the recipe. Here you will read what it is, and what more or less of it does.</p>
      </section>
    );
  }
  if (!isSetting(pick)) {
    return (
      <section className="lb-card">
        <h2 className="lb-h2">{CHOICES[pick].name}</h2>
        <p>{CHOICES[pick].about}</p>
      </section>
    );
  }
  const text = SETTINGS[pick];
  const went = last?.keys.includes(pick) ? direction(pick, last.before, recipe) : null;
  const [more, less] = pick === "includeBaseline" ? ["Yes", "No"] : ["More", "Less"];
  return (
    <section className="lb-card">
      <div>
        <h2 className="lb-h2">{text.name}</h2>
        <p className="lb-sm lb-mu">Also called: {text.term}</p>
      </div>
      <p>{text.about}</p>
      <dl className="lb-sides">
        <Side label={more} text={text.more} picked={went === "more"} />
        <Side label={less} text={text.less} picked={went === "less"} />
      </dl>
    </section>
  );
}

function Side({ label, text, picked }: { label: string; text: string; picked: boolean }) {
  return (
    <div className={cx("lb-side", picked && "lb-side-on")}>
      <dt>
        {label}
        {picked && <span className="lb-tag lb-tag-blue">your change</span>}
      </dt>
      <dd>{text}</dd>
    </div>
  );
}

function LastChangeCard({
  recipe,
  datasets,
  last,
  estimate,
  previous,
  onUndo,
}: {
  recipe: Recipe;
  datasets: ModelLabDataset[];
  last: LastChange | null;
  estimate: Estimate | null;
  previous: Estimate | null;
  onUndo: () => void;
}) {
  const change = last ? describeChange(last, recipe, datasets) : null;
  return (
    <section className="lb-card">
      <div role="status">
        <h2 id="lb-last-change" tabIndex={-1} className="lb-h2">
          {change ? change.title : "What it takes now"}
        </h2>
        {change && change.from !== null && change.from !== change.to && (
          <p className="lb-from-to">
            <span className="lb-sr">Before: </span>
            <span className="lb-mu">{change.from}</span>
            <span aria-hidden="true"> → </span>
            <span className="lb-sr">, now: </span>
            <strong>{change.to}</strong>
          </p>
        )}
        {change?.also && <p className="lb-sm">{change.also}</p>}
      </div>
      {estimate ? (
        <dl className="lb-effects">
          {effects(estimate, previous).map((effect) => (
            <EffectRow key={effect.id} effect={effect} />
          ))}
        </dl>
      ) : (
        <p className="lb-mu">{fitText(null).long}</p>
      )}
      <div className="lb-row">
        {last && (
          <Button
            onClick={() => {
              onUndo();
              focusWhenGone("lb-last-change");
            }}
            className="lb-btn"
          >
            Undo this change
          </Button>
        )}
        {estimate && <span className="lb-tag">estimates, not measured</span>}
      </div>
    </section>
  );
}

function EffectRow({ effect }: { effect: Effect }) {
  return (
    <div>
      <dt>{effect.label}</dt>
      <dd>{effect.value}</dd>
      {effect.note && <dd className={cx("lb-was", effect.better ? "lb-good" : "lb-warn")}>{effect.note}</dd>}
    </div>
  );
}
