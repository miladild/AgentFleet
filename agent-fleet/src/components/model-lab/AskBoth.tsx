"use client";

import { useId, useRef, useState } from "react";
import type { ModelLabAnswer, ModelLabAsk, ModelLabTrainingJob } from "@/wire/modelLab";
import { shareEqual } from "../shared/shareEqual";
import { useChainedPolling } from "../shared/usePolling";
import { Button } from "../ui/Button";
import { cx } from "../ui/cx";
import { elapsedText } from "./modelLabModel";
import { askTrainingModels, readTrainingAsk } from "./modelLabApi";

/** How often the answers are read while the models work on them. */
const POLL_MS = 3000;
/** After this many failed reads in a row the page stops reading and says so. */
const MAX_FAILURES = 5;
/** The longest question the server takes. */
const QUESTION_LIMIT = 4000;

const EXAMPLES = [
  { label: "Friendly reply", question: "Write a short, friendly reply to a customer who says: “My order has not arrived yet.”" },
  { label: "Simple explanation", question: "Explain in three sentences what a backup is, for somebody who never made one." },
  { label: "Turn into a list", question: "Turn this into a list with one line for each item: three apples, a loaf of bread and two bottles of milk." },
] as const;

type Side = "A" | "B";
type Choice = Side | "same";
/** Which answer the taught model is, and what the person chose. */
type Blind = { trained: Side; choice: Choice | null };

/**
 * The order of the answers and the choice, by job and question. It lives outside the component, so that closing the run and
 * opening it again neither swaps the answers nor hides them again.
 */
const blinds = new Map<string, Blind>();
const blindKey = (jobId: string, question: string) => `${jobId} ${question}`;
const newBlind = (): Blind => ({ trained: Math.random() < 0.5 ? "A" : "B", choice: null });

/**
 * One question to the untouched copy and to the taught model. The answers show without names until the person has chosen,
 * so that knowing which one is new does not decide it. Without an untouched copy it is one question and one answer.
 */
export function AskBoth({ job, blockedReason }: { job: ModelLabTrainingJob; blockedReason: string | null }) {
  const questionId = useId();
  const [question, setQuestion] = useState("");
  const [ask, setAsk] = useState<ModelLabAsk | null>(null);
  const [blind, setBlind] = useState<Blind | null>(null);
  const [sending, setSending] = useState(false);
  const [problem, setProblem] = useState<string | null>(null);
  // Counts the questions, and each one starts the reading again.
  const [round, setRound] = useState(0);
  const failures = useRef(0);

  const both = job.models.some((model) => model.kind === "baseline");
  const running = ask?.status === "running";

  const show = (next: ModelLabAsk, fresh: boolean) => {
    const key = blindKey(job.id, next.question);
    if (fresh || !blinds.has(key)) blinds.set(key, newBlind());
    setBlind(blinds.get(key) ?? null);
    setAsk((held) => shareEqual(held, next));
  };

  // The first read finds the last question again, for instance after the page was reloaded while it was being answered.
  useChainedPolling(
    async (isCurrent) => {
      const result = await readTrainingAsk(job.id);
      if (!isCurrent()) return;
      if (!result.ok) {
        // Nothing was asked yet: an older backend without questions says so once the person asks one.
        if (round === 0 && ask === null) return;
        failures.current += 1;
        if (failures.current < MAX_FAILURES) return POLL_MS;
        setAsk(null);
        setProblem(`The answers could not be read. ${result.message}`);
        return;
      }
      failures.current = 0;
      if (result.data === null) {
        if (round > 0 || ask !== null) {
          setAsk(null);
          setProblem("The lab was restarted before the answers were there. Ask again.");
        }
        return;
      }
      show(result.data, false);
      return result.data.status === "running" ? POLL_MS : undefined;
    },
    [job.id, round],
    { pauseWhenHidden: true },
  );

  const send = async () => {
    setSending(true);
    setProblem(null);
    const result = await askTrainingModels(job.id, question.trim());
    setSending(false);
    if (!result.ok) {
      setProblem(result.message);
      return;
    }
    failures.current = 0;
    show(result.data, true);
    setRound((count) => count + 1);
  };

  const choose = (choice: Choice) => {
    if (!ask || !blind) return;
    const chosen = { ...blind, choice };
    blinds.set(blindKey(job.id, ask.question), chosen);
    setBlind(chosen);
  };

  return (
    <div className="lr-stack">
      <p className="lr-quiet">
        {both
          ? "Ask the same question to the model before and after learning. You see both answers without names, choose the better one, and then see which was which."
          : "Ask your model a question. There is no untouched copy of this run, so there is nothing to compare the answer with."}
      </p>
      <div className="lr-stack-s">
        <label htmlFor={questionId}>Your question</label>
        <textarea
          id={questionId}
          className="ui-input lr-question"
          rows={3}
          maxLength={QUESTION_LIMIT}
          value={question}
          placeholder="Best: something like your examples, but not copied from them."
          onChange={(event) => setQuestion(event.target.value)}
        />
        <div className="lr-row" role="group" aria-label="Example questions">
          <span className="lr-quiet">Or try:</span>
          {EXAMPLES.map((example) => (
            <Button key={example.label} size="sm" title={example.question} onClick={() => setQuestion(example.question)}>
              {example.label}
            </Button>
          ))}
        </div>
      </div>
      <div className="lr-row">
        <Button variant="primary" disabled={question.trim() === "" || sending || running || blockedReason !== null} onClick={send}>
          {sending ? "Asking..." : both ? "Ask both" : "Ask"}
        </Button>
        <span className="lr-quiet">{blockedReason ?? "This takes a minute or more: each model has to be loaded first."}</span>
      </div>
      {problem && (
        <p className="lr-note lr-note-bad" role="alert">
          {problem}
        </p>
      )}
      <p className="lr-sr" role="status">
        {running ? "The question is being answered." : ask?.status === "done" ? "The answers are there." : ""}
      </p>
      {ask && <AskResult ask={ask} both={both} blind={blind} onChoose={choose} />}
    </div>
  );
}

/** The question with where it is: being answered, failed, or answered. */
function AskResult({ ask, both, blind, onChoose }: { ask: ModelLabAsk; both: boolean; blind: Blind | null; onChoose: (choice: Choice) => void }) {
  return (
    <div className="lr-ask" aria-busy={ask.status === "running"}>
      <p className="lr-asked">
        <span className="lr-quiet">You asked</span> {ask.question}
      </p>
      {ask.status === "running" && (
        <p className="lr-wait">
          <span className="lr-pulse" aria-hidden="true" />
          {both && (ask.baseline !== null || ask.trained !== null)
            ? "One answer is there. The other model is being loaded and asked."
            : "The model is being loaded and asked."}
        </p>
      )}
      {ask.status === "failed" && <p className="lr-note lr-note-bad">It could not be answered. {ask.error}</p>}
      {ask.status === "done" && ask.baseline && ask.trained && blind && (
        <BlindAnswers baseline={ask.baseline} trained={ask.trained} blind={blind} onChoose={onChoose} />
      )}
      {ask.status === "done" && !(ask.baseline && ask.trained) && (ask.trained ?? ask.baseline) && (
        <Answer title={ask.trained ? "Your model" : "Untouched copy"} answer={(ask.trained ?? ask.baseline)!} named />
      )}
    </div>
  );
}

/** The two answers as A and B, the choice between them, and then which was which. */
function BlindAnswers({
  baseline,
  trained,
  blind,
  onChoose,
}: {
  baseline: ModelLabAnswer;
  trained: ModelLabAnswer;
  blind: Blind;
  onChoose: (choice: Choice) => void;
}) {
  const verdictRef = useRef<HTMLParagraphElement>(null);
  const revealed = blind.choice !== null;
  const sides = (["A", "B"] as const).map((side) => ({ side, taught: side === blind.trained, answer: side === blind.trained ? trained : baseline }));
  const choose = (choice: Choice) => {
    onChoose(choice);
    // The buttons go away with the choice, so the focus moves to what replaces them.
    requestAnimationFrame(() => verdictRef.current?.focus());
  };
  return (
    <>
      <div className="lr-answers">
        {sides.map(({ side, taught, answer }) => (
          <Answer
            key={side}
            title={revealed ? `Answer ${side}: ${taught ? "your model" : "the untouched copy"}` : `Answer ${side}`}
            answer={answer}
            named={revealed}
            chosen={blind.choice === side}
          />
        ))}
      </div>
      {revealed ? (
        <p ref={verdictRef} tabIndex={-1} className="lr-note lr-note-plain">
          <b>{verdict(blind)}</b> One question is a first impression. Ask a few more before you decide.
        </p>
      ) : (
        <div className="lr-row" role="group" aria-label="Which answer is better?">
          <b>Which answer is better?</b>
          <Button onClick={() => choose("A")}>Answer A</Button>
          <Button onClick={() => choose("B")}>Answer B</Button>
          <Button onClick={() => choose("same")}>No difference</Button>
        </div>
      )}
    </>
  );
}

function verdict(blind: Blind): string {
  if (blind.choice === "same") return "You saw no difference.";
  return blind.choice === blind.trained ? "You chose your model: the learning helped here." : "You chose the untouched copy: the learning did not help here.";
}

/** One answer. Its model and its time show only when `named`: they would give away which one it is. */
function Answer({ title, answer, named, chosen }: { title: string; answer: ModelLabAnswer; named: boolean; chosen?: boolean }) {
  const time = elapsedText(answer.seconds);
  return (
    <section className={cx("lr-answer", chosen && "lr-answer-chosen")} aria-label={title}>
      <h5>
        {title}
        {chosen && <span className="lr-quiet"> (your choice)</span>}
      </h5>
      <p className="lr-answer-text">{answer.text.trim() === "" ? "It gave an empty answer." : answer.text}</p>
      {named && (
        <p className="lr-quiet">
          <code>{answer.model}</code>
          {time && `, answered in ${time}`}
        </p>
      )}
    </section>
  );
}
