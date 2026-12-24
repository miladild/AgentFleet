"use client";

import { useState } from "react";
import type { ModelLabModelSize } from "@/wire/modelLab";
import { Button, cx, Icon, Pill, SegmentedControl, type IconName } from "../ui";
import { gbText, minutesText } from "./figures";
import { answering, CARD_SPEED, RAM_SPEED, SPARE_GB, waysToFit } from "./estimateModel";
import { focusWhenGone } from "./focusWhenGone";
import { MapSetting, StepSlider } from "./MapSetting";
import {
  activity,
  answeringVerdict,
  CONTEXT_START,
  CONTEXT_STEPS,
  contextText,
  isRunOf,
  learningVerdict,
  PART_ABOUT,
  partSettings,
  shelves,
  type MapMode,
  type Tone,
  type Verdict,
} from "./memoryMapModel";
import { blockId, MemoryShelf } from "./MemoryShelf";
import type { Estimate, MemoryMapProps, MemoryPart, Recipe } from "./recipe";
import "./labMap.css";

/**
 * Where the parts of the model lie: on the graphics card, in normal memory and on the disk. Learning and answering are two
 * pictures, because they hold different things. Nothing can be moved here: a block explains itself and what changes its size.
 */
export function MemoryMap(props: MemoryMapProps) {
  const [mode, setMode] = useState<MapMode>("learn");
  return (
    <div className="lm-map">
      <div className="lm-head">
        <h2>{mode === "learn" ? "Where everything sits while it learns" : "Where your model sits when it answers"}</h2>
        <SegmentedControl
          label="What the map shows"
          value={mode}
          options={[
            { value: "learn", label: "While it learns" },
            { value: "answer", label: "When it answers" },
          ]}
          onChange={setMode}
        />
      </div>
      {mode === "learn" ? <LearningMap {...props} /> : <AnsweringMap {...props} />}
    </div>
  );
}

/** One block is open at a time. Closing it gives the focus back to the block. */
function usePickedBlock() {
  const [picked, setPicked] = useState<string | null>(null);
  return {
    picked,
    pick: (key: string) => setPicked((held) => (held === key ? null : key)),
    close: () => {
      if (picked !== null) document.getElementById(blockId(picked))?.focus();
      setPicked(null);
    },
  };
}

function LearningMap({ recipe, change, estimate, size, hardware, active }: MemoryMapProps) {
  const { picked, pick, close } = usePickedBlock();
  const now = activity(active);
  const same = active !== null && isRunOf(active, recipe);
  const ways = size && estimate ? waysToFit(recipe, size, estimate.cardGb) : [];
  const verdict = learningVerdict(estimate, recipe.baseId !== "");
  return (
    <>
      <p className="lm-muted">
        The model has to be on the graphics card to learn, so the blocks stay where they are. Pick one to see what it is and what makes it
        smaller.
      </p>
      {now && (
        <p className="lm-now" role="status">
          <Pill tone="blue">Running now</Pill> {now.text}
          {!same && " The blocks below are for your next model, not for the one that is running."}
        </p>
      )}
      <VerdictNote id="lm-verdict" verdict={verdict} estimated={estimate !== null}>
        {ways.length > 0 && (
          <div className="lm-ways">
            <span>Ways to make room:</span>
            {ways.map((way) => (
              <Button
                key={way.label}
                onClick={() => {
                  change(way.patch);
                  focusWhenGone("lm-verdict");
                }}
              >
                {way.label} (about {gbText(way.totalGb)})
              </Button>
            ))}
          </div>
        )}
        {estimate?.copyTooBig && (
          <div className="lm-ways">
            <Button
              onClick={() => {
                change({ includeBaseline: false });
                focusWhenGone("lm-verdict");
              }}
            >
              Leave the untouched copy out
            </Button>
          </div>
        )}
        {ways.length === 0 && verdict.tone === "bad" && <p>Smaller settings do not help enough. Choose a smaller model.</p>}
      </VerdictNote>
      {estimate && estimate.warnings.length > 0 && (
        <ul className="lm-warnings" aria-label="Good to know before you start">
          {estimate.warnings.map((warning) => (
            <li key={warning}>
              <Icon name="alert" /> <span>{warning}</span>
            </li>
          ))}
        </ul>
      )}
      <div className="lm-shelves">
        {shelves(estimate?.parts ?? [], hardware, estimate?.diskGb).map((shelf) => (
          <MemoryShelf
            key={shelf.id}
            shelf={shelf}
            picked={picked}
            onPick={pick}
            inUse={same ? now?.inUse : undefined}
            empty={recipe.baseId === "" ? "Nothing to show yet." : "Not known for this model."}
            note={shelf.id === "ssd" ? joinedNote(estimate) : null}
          >
            {(part) => (
              <PartDetail part={part} mode="learn" recipe={recipe} change={change} onClose={close}>
                {part.place === "card" && part.id !== "spare" && <p>It has to stay on the graphics card while the model learns.</p>}
              </PartDetail>
            )}
          </MemoryShelf>
        ))}
      </div>
      {estimate && size && <LearningSums estimate={estimate} size={size} recipe={recipe} />}
    </>
  );
}

function AnsweringMap({ recipe, change, size, hardware }: MemoryMapProps) {
  const { picked, pick, close } = usePickedBlock();
  const [context, setContext] = useState<number>(CONTEXT_START);
  const picture = size && answering(recipe.compression, size, hardware, context);
  const contextControl = (
    <div className="lm-setting">
      <p className="lm-setting-head">
        <b>How much it can read at once</b> <span className="lm-muted">context size</span> <Pill tone="amber">what if</Pill>
        <span className="lm-setting-value">{contextText(context)}</span>
      </p>
      <StepSlider label="What if: how much it can read at once" steps={CONTEXT_STEPS} value={context} unit="tokens" onChange={setContext} />
      <p className="lm-muted">
        Only for trying out: this changes the picture and nothing else. The real size is set in the settings of the machine, and not every
        model can read this much.
      </p>
    </div>
  );
  return (
    <>
      <p className="lm-muted">
        You do not place these blocks. Ollama, the program that runs the finished model, fills the graphics card first and puts the rest in
        normal memory.
      </p>
      <VerdictNote verdict={answeringVerdict(picture, recipe.baseId !== "")} estimated={picture !== null} />
      {picture && contextControl}
      <div className="lm-shelves">
        {shelves(picture?.parts ?? [], hardware).map((shelf) => (
          <MemoryShelf
            key={shelf.id}
            shelf={shelf}
            picked={picked}
            onPick={pick}
            placedBy={picture && shelf.id !== "ssd" ? "Ollama decides" : undefined}
            empty={picture && shelf.id === "ram" ? "No part of the model. Everything fits on the graphics card." : "Nothing to show yet."}
            note={picture && shelf.id === "ram" && shelf.parts.length > 0 ? "The system and your programs use a part of this memory too." : null}
          >
            {(part) => (
              <PartDetail part={part} mode="answer" recipe={recipe} change={change} onClose={close}>
                {part.id === "conversation" && <p>To see it shrink or grow, move the “what if” slider above the shelves.</p>}
                {part.id === "file" && part.place === "card" && (
                  <p>Every word it writes passes through every layer, so it is fastest when all of them are here.</p>
                )}
                {part.id === "file" && part.place === "ram" && <p>These layers are read from slower memory for every word.</p>}
                {part.id === "file" && part.place === "ssd" && <p>It is copied up when the model starts. No part is read from here while it answers.</p>}
              </PartDetail>
            )}
          </MemoryShelf>
        ))}
      </div>
      {picture && (
        <details className="lm-sums">
          <summary>How this is worked out</summary>
          <ul>
            <Sum text="Finished file: weights × bytes for each weight" value={gbText(picture.fileGb)} />
            <Sum text="Conversation memory: context size × bytes for each token, counted as full" value={gbText(picture.conversationGb)} />
            <Sum text="Assumed speed of the graphics memory" value={`${CARD_SPEED} GB a second`} />
            <Sum text="Assumed speed of the normal memory" value={`${RAM_SPEED} GB a second`} />
          </ul>
          <p className="lm-muted">Rough estimates. The speeds are assumed, not measured on your computer.</p>
        </details>
      )}
    </>
  );
}

/** What the picked block is, and the settings that change its size. */
function PartDetail({
  part,
  mode,
  recipe,
  change,
  onClose,
  children,
}: {
  part: MemoryPart;
  mode: MapMode;
  recipe: Recipe;
  change: (patch: Partial<Recipe>) => void;
  onClose: () => void;
  children?: React.ReactNode;
}) {
  return (
    <>
      <div className="lm-detail-head">
        <h4>{part.label}</h4>
        <span>about {gbText(part.gb)}</span>
        <Button variant="ghost" size="sm" icon="close" iconOnly aria-label={`Close ${part.label}`} onClick={onClose} />
      </div>
      <p>{PART_ABOUT[part.id]}</p>
      {children}
      {part.setting === "base" && <p>Only a smaller model makes it smaller.</p>}
      <div className="lm-settings">
        {partSettings(part, mode).map((setting) => (
          <MapSetting key={setting} setting={setting} recipe={recipe} change={change} />
        ))}
      </div>
    </>
  );
}

const TONE_ICON: Record<Tone, IconName> = { good: "checkCircle", warn: "alert", bad: "crossCircle", plain: "help" };

/** The answer in one sentence, before the picture. It is read out again when a slider changes it. */
function VerdictNote({ id, verdict, estimated, children }: { id?: string; verdict: Verdict; estimated: boolean; children?: React.ReactNode }) {
  return (
    <div className={cx("lm-verdict", `lm-verdict-${verdict.tone}`)}>
      <Icon name={TONE_ICON[verdict.tone]} size={20} />
      <div>
        <div role="status">
          <p id={id} tabIndex={id === undefined ? undefined : -1} className="lm-verdict-title">
            <b>{verdict.title}</b> {estimated && <Pill>estimate</Pill>}
          </p>
          <p>{verdict.text}</p>
        </div>
        {children}
      </div>
    </div>
  );
}

/** The disk holds one more large file for a while; it is not a block, because it is gone when the job ends. */
function joinedNote(estimate: Estimate | null): string | null {
  if (!estimate) return null;
  const files = estimate.parts.filter((part) => part.place === "ssd").reduce((sum, part) => sum + part.gb, 0);
  return `About ${gbText(estimate.diskGb - files)} of this is needed only for a while, to join the model and what it learned at full size.`;
}

function LearningSums({ estimate, size, recipe }: { estimate: Estimate; size: ModelLabModelSize; recipe: Recipe }) {
  const gb = (id: MemoryPart["id"]) => gbText(estimate.parts.find((part) => part.id === id)?.gb ?? 0);
  return (
    <details className="lm-sums">
      <summary>How this is worked out</summary>
      <ul>
        <Sum text={`The model: ${size.weightsB} billion weights × 0.65 bytes`} value={gb("model")} />
        <Sum text={`The learned part: size ${recipe.loraRank} × widths of the layers × 10 bytes`} value={gb("learned")} />
        <Sum text="Working space: 1 GB + examples at once × longest example ÷ 2,048 × 0.9 GB × model width ÷ 4,096" value={gb("working")} />
        <Sum text="Kept free for the screen and the driver" value={gbText(SPARE_GB)} />
        <Sum
          text={`Time: tokens to read ÷ an assumed ${size.tokensPerSecond.toLocaleString("en-US")} a second, plus loading and saving`}
          value={minutesText(estimate.minutes)}
        />
      </ul>
      <p className="lm-muted">Rough estimates that no run has confirmed yet.</p>
    </details>
  );
}

function Sum({ text, value }: { text: string; value: string }) {
  return (
    <li>
      <span>{text}</span>
      <span>{value}</span>
    </li>
  );
}
