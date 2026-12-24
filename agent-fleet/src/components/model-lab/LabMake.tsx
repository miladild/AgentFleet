"use client";

import { useCallback, useEffect, useId, useMemo, useRef, useState } from "react";
import type { ModelLabDataset, ModelLabTrainingBases, ModelLabTrainingJob } from "@/wire/modelLab";
import { Button } from "../ui/Button";
import { cx } from "../ui/cx";
import { Icon } from "../ui/icons";
import { SegmentedControl } from "../ui/SegmentedControl";
import { estimate as estimateRecipe } from "./estimateModel";
import { GOAL_WORDS } from "./goalWords";
import { GuidedPath, openAtCheck } from "./GuidedPath";
import {
  RECIPE_STORAGE_KEY,
  WAYS,
  WAY_STORAGE_KEY,
  datasetAfterReload,
  engineState,
  parseSavedRecipe,
  parseWay,
  plainNumber,
  recordChange,
  settingValue,
  shortModelName,
  type LastChange,
} from "./labMakeModel";
import type { ReuseSource } from "./LabRuns";
import { MemoryMap } from "./MemoryMap";
import { listDatasets, listTrainingBases, listTrainingJobs, readDatasetLengths } from "./modelLabApi";
import type { ActiveRun, LabWay, Recipe } from "./recipe";
import { emptyRecipe, freeName, recipeProblems, restoreRecipe, toRequest } from "./recipeModel";
import { StartPanel } from "./StartPanel";
import { TrainingEngine } from "./TrainingEngine";
import { useLoad } from "./useLoad";
import { NameField, TypedBase, Workbench } from "./Workbench";

/** A patch for the recipe from another section (settings to try again after a failure). A new object is a new request. */
export type ReuseRequest = { patch: Partial<Recipe>; from: ReuseSource };

/**
 * Making a model: one recipe with three views, the ready checks with Start, and the training engine. The recipe and the
 * chosen view are kept in this browser. They are read after the page has loaded, together with the lab's own lists, so
 * the first paint is the same on the server and in the browser.
 */
export function LabMake({
  open,
  busyReason,
  active,
  reuse,
  onOpenDatasets,
  onStarted,
  onShowRun,
}: {
  /** Whether this section is the one on screen. */
  open: boolean;
  busyReason: string | null;
  /** The run that is going now, or null. */
  active: ActiveRun | null;
  reuse: ReuseRequest | null;
  onOpenDatasets: () => void;
  onStarted: (job: ModelLabTrainingJob) => void;
  onShowRun: () => void;
}) {
  const bases = useLoad<ModelLabTrainingBases, null>(null, () => listTrainingBases(), { keepData: true });
  const datasets = useLoad<ModelLabDataset[], null>(null, () => listDatasets(), { keepData: true });
  const jobs = useLoad<ModelLabTrainingJob[], null>(null, () => listTrainingJobs(), { keepData: true });
  const takenNames = useMemo(() => (jobs.load.status === "ready" ? jobs.load.data.map((job) => job.name) : []), [jobs.load]);
  const baseData = bases.load.status === "ready" ? bases.load.data : null;
  const datasetList = datasets.load.status === "ready" ? datasets.load.data : null;

  const [way, setWay] = useState<LabWay>("guided");
  const [recipe, setRecipe] = useState<Recipe | null>(null);
  const [last, setLast] = useState<LastChange | null>(null);
  // The request the recipe was last filled in from. The guided view is made anew for each one, so it opens at its last step.
  const [filledIn, setFilledIn] = useState<ReuseRequest | null>(null);
  const [fills, setFills] = useState(0);

  // The recipe begins once both lists are here: the one kept in this browser, or a fresh one.
  const knownDatasets = useRef<ModelLabDataset[]>([]);
  useEffect(() => {
    if (baseData === null || datasetList === null) return;
    const before = knownDatasets.current;
    knownDatasets.current = datasetList;
    setRecipe((held) => {
      if (held !== null) return { ...held, datasetId: datasetAfterReload(held.datasetId, before, datasetList) };
      const saved = parseSavedRecipe(readStored(RECIPE_STORAGE_KEY));
      return saved === null ? emptyRecipe(baseData.bases, datasetList) : restoreRecipe(saved, baseData.bases, datasetList);
    });
  }, [baseData, datasetList]);
  useEffect(() => setWay(parseWay(readStored(WAY_STORAGE_KEY))), []);
  useEffect(() => {
    if (recipe !== null) store(RECIPE_STORAGE_KEY, JSON.stringify(recipe));
  }, [recipe]);

  // Coming back to this section reads the datasets and the jobs again: some may have been made or deleted meanwhile.
  const wasOpen = useRef(open);
  const reloadDatasets = datasets.retry;
  const reloadJobs = jobs.retry;
  useEffect(() => {
    if (open && !wasOpen.current) {
      reloadDatasets();
      reloadJobs();
    }
    wasOpen.current = open;
  }, [open, reloadDatasets, reloadJobs]);

  // The newest recipe, so that `change` stays the same function and two changes in a row build on each other.
  const newest = useRef(recipe);
  useEffect(() => {
    newest.current = recipe;
  }, [recipe]);
  const change = useCallback((patch: Partial<Recipe>) => {
    const from = newest.current;
    if (from === null) return;
    const to = { ...from, ...patch };
    newest.current = to;
    setRecipe(to);
    const at = Date.now();
    setLast((held) => recordChange(held, from, to, at));
  }, []);
  const undo = () => {
    if (last === null) return;
    // Only what the change touched goes back; examples picked by a reload since then stay.
    const restored = Object.fromEntries(last.keys.map((key) => [key, last.before[key]])) as Partial<Recipe>;
    setRecipe((held) => (held === null ? held : { ...held, ...restored }));
    setLast(null);
  };

  const ready = recipe !== null;
  useEffect(() => {
    if (reuse === null || !ready) return;
    change(reuse.patch);
    openAtCheck();
    setFilledIn(reuse);
    setFills((count) => count + 1);
  }, [reuse, ready, change]);

  const lengthsOf = useLengths(recipe?.datasetId ?? "");
  const baseList = baseData?.bases;
  const hardware = baseData?.hardware ?? null;
  const estimateOf = useCallback(
    (entry: Recipe) => (baseList ? estimateRecipe(entry, baseList, hardware, lengthsOf(entry.datasetId)) : null),
    [baseList, hardware, lengthsOf],
  );
  const estimate = useMemo(() => (recipe ? estimateOf(recipe) : null), [recipe, estimateOf]);
  const previous = useMemo(() => (last ? estimateOf(last.before) : null), [last, estimateOf]);

  const chooseWay = (next: LabWay) => {
    setWay(next);
    store(WAY_STORAGE_KEY, next);
  };

  const started = (job: ModelLabTrainingJob) => {
    // The name is taken now, so the next recipe gets one that is free.
    setRecipe((held) => (held === null ? held : { ...held, name: freeName(held.name, [...takenNames, job.name]) }));
    setLast(null);
    setFilledIn(null);
    onStarted(job);
  };

  // One silent backend fails both lists: one message, whose button reads both again.
  const retryLists = () => {
    bases.retry();
    if (datasets.load.status === "error") datasets.retry();
  };
  const engine = <EngineBox bases={baseData} failed={bases.load.status === "error" ? bases.load.message : null} busyReason={busyReason} onReload={retryLists} />;
  const datasetsFailed = datasets.load.status === "error" ? datasets.load.message : null;

  if (recipe === null || baseData === null || datasetList === null) {
    // The engine box is the second child here and below, so it is kept, not made anew, when the lists arrive.
    return (
      <div className="lb-make">
        {null}
        {engine}
        {datasetsFailed !== null && bases.load.status !== "error" && (
          <div className="lb-note lb-note-bad" role="alert">
            <p>Could not load your examples. {datasetsFailed}</p>
            <Button onClick={datasets.retry} className="lb-btn">
              Try again
            </Button>
          </div>
        )}
        {bases.load.status !== "error" && datasetsFailed === null && <p className="lb-mu">Getting the models and your examples...</p>}
      </div>
    );
  }

  const problems = recipeProblems(recipe, baseData.bases, datasetList);
  const view = {
    recipe,
    change,
    estimate,
    size: recipe.stockModel === null ? (baseData.bases.find((base) => base.id === recipe.baseId)?.size ?? null) : null,
    hardware,
    active,
  };
  const start = (
    <StartPanel
      request={toRequest(recipe, baseData.bases, datasetList)}
      problems={problems}
      estimate={estimate}
      environment={baseData.environment}
      busyReason={busyReason}
      learning={active !== null}
      open={open}
      bare={way === "guided"}
      onStarted={started}
      onShowRun={onShowRun}
    />
  );

  return (
    <div className="lb-make">
      <div className="lb-ways">
        <SegmentedControl label="How to make it" value={way} options={WAYS} onChange={chooseWay} className="lb-ways-switch" />
        <p className="lb-sm lb-mu">{WAY_NOTE[way]}</p>
      </div>
      {engine}
      {filledIn !== null && (
        <p className="lb-note" role="status">
          Filled in from {filledIn.from.name}{filledIn.from.changed ? ", with the suggested changes" : ""}. Look it over, then start.
        </p>
      )}
      {way === "guided" && (
        <GuidedPath
          key={fills}
          recipe={recipe}
          change={change}
          estimate={estimate}
          bases={baseData.bases}
          datasets={datasetList}
          lengths={lengthsOf(recipe.datasetId)}
          onOpenDatasets={onOpenDatasets}
          start={start}
          takenNames={takenNames}
        />
      )}
      {way === "map" && (
        <div className="lb-map">
          <RecipeBar recipe={recipe} change={change} bases={baseData.bases} datasets={datasetList} problems={problems} onOpenDatasets={onOpenDatasets} />
          <p className="lb-sm lb-mu lb-map-rest">
            Goal: {recipe.goal ? GOAL_WORDS[recipe.goal].name.toLowerCase() : "not chosen"}. It goes through the examples{" "}
            {settingValue("epochs", recipe)}. Change these in Guided or Workbench.
          </p>
          <div className="lb-middle">
            <MemoryMap {...view} />
          </div>
          {start}
        </div>
      )}
      {way === "workbench" && (
        <Workbench
          {...view}
          bases={baseData.bases}
          datasets={datasetList}
          problems={problems}
          takenNames={takenNames}
          estimateOf={estimateOf}
          last={last}
          previous={previous}
          onUndo={undo}
          onOpenDatasets={onOpenDatasets}
          start={start}
        />
      )}
    </div>
  );
}

const WAY_NOTE: Record<LabWay, string> = {
  guided: "A few questions, one at a time. Good for a first model.",
  map: "See what goes where on your computer, while it learns and when it answers.",
  workbench: "Everything at once, with what each change does.",
};

/** The value of the model choice that means "type the name instead". */
const OTHER_BASE = "__other__";

/** The recipe in one row, for the memory map: model, examples and name. The map itself changes the rest. */
function RecipeBar({
  recipe,
  change,
  bases,
  datasets,
  problems,
  onOpenDatasets,
}: {
  recipe: Recipe;
  change: (patch: Partial<Recipe>) => void;
  bases: ModelLabTrainingBases["bases"];
  datasets: ModelLabDataset[];
  problems: Partial<Record<string, string>>;
  onOpenDatasets: () => void;
}) {
  const ids = useId();
  const typed = recipe.stockModel !== null;
  const known = datasets.some((dataset) => dataset.id === recipe.datasetId);
  return (
    <section className="lb-card lb-bar" aria-label="Your recipe">
      <div className="lb-field">
        <label htmlFor={`${ids}-base`}>Starting model</label>
        <select
          id={`${ids}-base`}
          className="ui-input lb-input"
          value={typed ? OTHER_BASE : recipe.baseId}
          onChange={(event) => change(event.target.value === OTHER_BASE ? { baseId: "", stockModel: "" } : { baseId: event.target.value, stockModel: null })}
        >
          {!typed && !bases.some((base) => base.id === recipe.baseId) && <option value={recipe.baseId}>Pick a model</option>}
          {bases.map((base) => (
            <option key={base.id} value={base.id}>
              {shortModelName(base.id)}
            </option>
          ))}
          <option value={OTHER_BASE}>Another model...</option>
        </select>
      </div>
      <div className="lb-field">
        <label htmlFor={`${ids}-data`}>Examples</label>
        <div className="lb-join">
          {datasets.length > 0 && (
            <select id={`${ids}-data`} className="ui-input lb-input" value={recipe.datasetId} onChange={(event) => change({ datasetId: event.target.value })}>
              {!known && <option value={recipe.datasetId}>Pick your examples</option>}
              {datasets.map((dataset) => (
                <option key={dataset.id} value={dataset.id}>
                  {dataset.name} ({plainNumber(dataset.examples)})
                </option>
              ))}
            </select>
          )}
          <Button id={datasets.length > 0 ? undefined : `${ids}-data`} onClick={onOpenDatasets} icon="plus" className="lb-btn">
            Add
          </Button>
        </div>
      </div>
      <NameField recipe={recipe} change={change} problem={problems.name} />
      {typed && <TypedBase recipe={recipe} change={change} problems={problems} />}
    </section>
  );
}

/**
 * The training engine: one line while all is well, and the whole box in front when it is missing or broken. The box stays
 * mounted while it is closed, so an update that is running is still followed.
 */
function EngineBox({
  bases,
  failed,
  busyReason,
  onReload,
}: {
  bases: ModelLabTrainingBases | null;
  /** Why the setup could not be read, or null. */
  failed: string | null;
  busyReason: string | null;
  onReload: () => void;
}) {
  const id = useId();
  const state = failed !== null ? { text: "could not be read", tone: "amber" as const, trouble: true } : engineState(bases?.environment);
  const [open, setOpen] = useState(false);
  // Trouble opens the box by itself. It stays open afterwards, so the result of a repair can be read.
  useEffect(() => {
    if (state.trouble) setOpen(true);
  }, [state.trouble]);
  const environment = bases?.environment;
  return (
    <div className="lb-engine">
      <button type="button" className="lb-engine-line" aria-expanded={open} aria-controls={id} onClick={() => setOpen(!open)}>
        <Icon name="chevronRight" size={14} className={cx("lb-chevron", open && "lb-chevron-open")} />
        Training engine
        <span className={cx("lb-tag", state.tone !== "plain" && `lb-tag-${state.tone}`)}>{state.text}</span>
      </button>
      <div id={id} hidden={!open} className="lb-engine-box">
        {failed !== null && (
          <div className="lb-note lb-note-bad" role="alert">
            <p>The lab does not answer. Check that the fleet is running, then try again. {failed}</p>
            <Button onClick={onReload} className="lb-btn">
              Try again
            </Button>
          </div>
        )}
        {environment && !environment.ready && (
          <div className="lb-note lb-note-bad" role="alert">
            <p>
              <strong>Teaching is not set up on this computer yet.</strong>{" "}
              {environment.problem?.includes("setup.sh")
                ? environment.problem
                : `${environment.problem ? `${environment.problem} ` : ""}Somebody has to run the setup script once: scripts/model-lab/setup.sh, in WSL (the Linux part of Windows).`}{" "}
              You can fill in your recipe meanwhile.
            </p>
            <Button onClick={onReload} className="lb-btn">
              Check again
            </Button>
          </div>
        )}
        {failed === null && environment?.runtime?.state !== "missing" && <TrainingEngine runtime={bases ? (bases.environment.runtime ?? null) : undefined} busyReason={busyReason} onChanged={onReload} />}
      </div>
    </div>
  );
}

/**
 * The lengths of the picked dataset's examples. Those of datasets picked before are kept, so the figures from before a change
 * of dataset stay right. A dataset whose lengths cannot be read has none, and the page says nothing about them.
 */
function useLengths(datasetId: string): (id: string) => number[] | null {
  const [known, setKnown] = useState<Record<string, number[]>>({});
  const missing = datasetId !== "" && known[datasetId] === undefined;
  useEffect(() => {
    if (!missing) return;
    let current = true;
    void readDatasetLengths(datasetId).then((result) => {
      if (current && result.ok) setKnown((held) => ({ ...held, [datasetId]: result.data.lengths }));
    });
    return () => {
      current = false;
    };
  }, [datasetId, missing]);
  return useCallback((id: string) => known[id] ?? null, [known]);
}

/** A value kept in this browser, or null when there is none or the browser refuses to say. */
function readStored(key: string): string | null {
  try {
    return window.localStorage.getItem(key);
  } catch {
    return null;
  }
}

function store(key: string, value: string): void {
  try {
    window.localStorage.setItem(key, value);
  } catch {
    // Private windows can refuse this. The page works on; it only forgets the recipe when it is closed.
  }
}
