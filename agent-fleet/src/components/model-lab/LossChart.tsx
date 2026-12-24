"use client";

import { useState, type PointerEvent } from "react";
import type { ModelLabLossPoint } from "@/wire/modelLab";
import { cx } from "../ui/cx";
import { lossMeaning, lossPoints, lossTicks, lossTrend } from "./runModel";

/** The drawing's own size. It is stretched to the space it gets; the texts and dots lie over it, so they are not stretched. */
const WIDTH = 1000;
const HEIGHT = 100;

/**
 * How far off the model's answers were at each step, as a line, with one sentence that says what it means. Pointing at the
 * chart, or the arrow keys, show one step; the same figures are in a table below.
 */
export function LossChart({ history, totalSteps, running }: { history: ModelLabLossPoint[]; totalSteps: number; running: boolean }) {
  const [picked, setPicked] = useState<number | null>(null);
  const points = lossPoints(history);
  const first = points[0];
  const last = points.at(-1);
  if (!first || !last) return null;

  const ticks = lossTicks(points);
  const top = ticks[ticks.length - 1];
  // The line grows into the room for the steps that are still to come.
  const lastStep = Math.max(totalSteps, last.step, first.step + 1);
  const across = (point: ModelLabLossPoint) => (point.step - first.step) / (lastStep - first.step);
  const down = (loss: number) => 1 - loss / top;
  const line = points.map((point) => `${(across(point) * WIDTH).toFixed(1)},${(down(point.loss) * HEIGHT).toFixed(2)}`).join(" L");
  const shown = picked === null ? null : (points[Math.min(picked, points.length - 1)] ?? null);
  const meaning = lossMeaning(lossTrend(points), running);

  const pointAt = (event: PointerEvent<HTMLInputElement>) => {
    const box = event.currentTarget.getBoundingClientRect();
    const step = first.step + ((event.clientX - box.left) / box.width) * (lastStep - first.step);
    let nearest = 0;
    points.forEach((point, index) => {
      if (Math.abs(point.step - step) < Math.abs(points[nearest].step - step)) nearest = index;
    });
    setPicked(nearest);
  };

  return (
    <figure className="lr-chart">
      <figcaption className="lr-chart-head">
        <span>
          <b>How far off its answers are</b> <span className="lr-quiet">(loss, lower is closer)</span>
        </span>
        <span className="lr-quiet">
          {first.loss.toFixed(2)} at the start, {last.loss.toFixed(2)} {running ? "now" : "at the end"}
        </span>
      </figcaption>
      <div className="lr-plot-row">
        <div className="lr-axis-y" aria-hidden="true">
          {ticks.map((tick) => (
            <span key={tick} style={{ top: `${down(tick) * 100}%` }}>
              {Number(tick.toFixed(3))}
            </span>
          ))}
        </div>
        <div className="lr-plot">
          <svg viewBox={`0 0 ${WIDTH} ${HEIGHT}`} preserveAspectRatio="none" aria-hidden="true">
            {ticks.map((tick) => (
              <line key={tick} className="lr-grid" x1={0} x2={WIDTH} y1={down(tick) * HEIGHT} y2={down(tick) * HEIGHT} />
            ))}
            <path className="lr-area" d={`M0,${HEIGHT} L${line} L${across(last) * WIDTH},${HEIGHT} Z`} />
            <path className="lr-line" d={`M${line}`} />
          </svg>
          <span className="lr-dot" aria-hidden="true" style={{ left: `${across(last) * 100}%`, top: `${down(last.loss) * 100}%` }} />
          {shown && (
            <div aria-hidden="true">
              <span className="lr-cross" style={{ left: `${across(shown) * 100}%` }} />
              <span className="lr-dot" style={{ left: `${across(shown) * 100}%`, top: `${down(shown.loss) * 100}%` }} />
              <span className={cx("lr-tip", across(shown) > 0.5 && "lr-tip-left")} style={{ left: `${across(shown) * 100}%` }}>
                <b>{shown.loss.toFixed(3)}</b> step {shown.step}
              </span>
            </div>
          )}
          {/* A real slider lies over the plot, so the arrow keys and touch work without code of our own. */}
          <input
            type="range"
            min={0}
            max={points.length - 1}
            value={Math.min(picked ?? points.length - 1, points.length - 1)}
            aria-label={`How far off its answers are, step by step. From ${first.loss.toFixed(2)} at step ${first.step} to ${last.loss.toFixed(2)} at step ${last.step}.`}
            aria-valuetext={`Step ${(shown ?? last).step}: ${(shown ?? last).loss.toFixed(3)}`}
            onChange={(event) => setPicked(Number(event.target.value))}
            onPointerMove={pointAt}
            onPointerLeave={() => setPicked(null)}
            onBlur={() => setPicked(null)}
          />
        </div>
      </div>
      <div className="lr-axis-x" aria-hidden="true">
        <span>Step {first.step}</span>
        <span>Step {lastStep}</span>
      </div>
      <p className="lr-meaning">{meaning}</p>
      <details className="lr-more">
        <summary>Show the figures</summary>
        <div className="lr-table-box" tabIndex={0} role="region" aria-label="Loss at each step">
          <table>
            <thead>
              <tr>
                <th scope="col">Step</th>
                <th scope="col">Loss</th>
              </tr>
            </thead>
            <tbody>
              {points.map((point) => (
                <tr key={point.step}>
                  <td>{point.step}</td>
                  <td>{point.loss.toFixed(3)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </details>
    </figure>
  );
}
