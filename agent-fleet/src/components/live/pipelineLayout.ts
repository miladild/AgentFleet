import { type PlanStep } from "../plan/PlanCard";

// ---------- layout of the pipeline ----------

/** The steps that run side by side in one stage of the pipeline. */
export type Stage = PlanStep[];

/** A step with its top-left corner on the pipeline canvas and the index of the stage it sits in. */
export type Placed = { step: PlanStep; x: number; y: number; stage: number };

/** A drawn link between two placed steps, with the SVG path data of its curve. */
export type Edge = { from: Placed; to: Placed; d: string };

/** Width of one step card on the pipeline canvas. */
export const NODE_W = 236;

/** Height of one step card on the pipeline canvas. */
export const NODE_H = 108;

const GAP_MAIN = 66;

const GAP_CROSS = 18;

const PAD = 18;

/**
 * Steps in stages. With dependencies, a stage is the steps that are the same number of hops from the start of the plan,
 * so independent steps stand side by side; without them (a plan from an older backend), a parallel group is one stage and
 * every other step a stage of its own.
 */
export function stagesOf(steps: PlanStep[]): Stage[] {
  if (!steps.some((step) => step.dependsOn != null)) {
    const stages: Stage[] = [];
    for (const step of steps) {
      const last = stages[stages.length - 1];
      if (last && step.parallelGroup && last[0].parallelGroup === step.parallelGroup) last.push(step);
      else stages.push([step]);
    }
    return stages;
  }

  const byId = new Map(steps.map((step) => [step.id, step]));
  const depth = new Map<number, number>();
  const levelOf = (step: PlanStep, trail: Set<number>): number => {
    const known = depth.get(step.id);
    if (known !== undefined) return known;
    if (trail.has(step.id)) return 0;
    trail.add(step.id);
    const level = Math.max(-1, ...(step.dependsOn ?? []).map((id) => (byId.has(id) ? levelOf(byId.get(id)!, trail) : -1))) + 1;
    trail.delete(step.id);
    depth.set(step.id, level);
    return level;
  };
  const stages: Stage[] = [];
  for (const step of steps) {
    const level = levelOf(step, new Set());
    (stages[level] ??= []).push(step);
  }
  return stages.filter(Boolean);
}

/**
 * The dependencies worth drawing: each step's own, less those another of its dependencies already implies, so the last
 * step (which waits for all) has a line from the steps just before it and not from every step. Null for a plan without
 * dependencies, which is drawn as before.
 */
export function drawnDependencies(steps: PlanStep[]): Array<[number, number]> | null {
  if (!steps.some((step) => step.dependsOn != null)) return null;
  const dependencies = new Map(steps.map((step) => [step.id, step.dependsOn ?? []]));
  const ancestors = (id: number, seen = new Set<number>()): Set<number> => {
    for (const dependency of dependencies.get(id) ?? []) {
      if (!seen.has(dependency)) {
        seen.add(dependency);
        ancestors(dependency, seen);
      }
    }
    return seen;
  };
  const pairs: Array<[number, number]> = [];
  for (const step of steps) {
    const own = dependencies.get(step.id) ?? [];
    for (const dependency of own) {
      if (!own.some((other) => other !== dependency && ancestors(other).has(dependency))) pairs.push([dependency, step.id]);
    }
  }
  return pairs;
}

/**
 * Places the stages as columns (or rows when vertical) and works out the links between them. With no explicit pairs,
 * every step is linked to every step of the next stage; with pairs, only the listed step ids are linked.
 */
export function layout(stages: Stage[], vertical: boolean, pairs: Array<[number, number]> | null) {
  const along = vertical ? NODE_H : NODE_W;
  const across = vertical ? NODE_W : NODE_H;
  const widest = Math.max(1, ...stages.map((stage) => stage.length));
  const span = widest * across + (widest - 1) * GAP_CROSS;
  const placed: Placed[] = [];
  stages.forEach((stage, index) => {
    const main = PAD + index * (along + GAP_MAIN);
    const used = stage.length * across + (stage.length - 1) * GAP_CROSS;
    stage.forEach((step, j) => {
      const cross = PAD + (span - used) / 2 + j * (across + GAP_CROSS);
      placed.push(vertical ? { step, x: cross, y: main, stage: index } : { step, x: main, y: cross, stage: index });
    });
  });
  const mainSize = PAD * 2 + stages.length * along + Math.max(0, stages.length - 1) * GAP_MAIN;
  const crossSize = PAD * 2 + span;
  const edges: Edge[] = [];
  const link = (from: Placed, to: Placed) => {
        const d = vertical
          ? (() => {
              const x1 = from.x + NODE_W / 2, y1 = from.y + NODE_H, x2 = to.x + NODE_W / 2, y2 = to.y;
              const mid = (y1 + y2) / 2;
              return `M ${x1} ${y1} C ${x1} ${mid}, ${x2} ${mid}, ${x2} ${y2}`;
            })()
          : (() => {
              const x1 = from.x + NODE_W, y1 = from.y + NODE_H / 2, x2 = to.x, y2 = to.y + NODE_H / 2;
              const mid = (x1 + x2) / 2;
              return `M ${x1} ${y1} C ${mid} ${y1}, ${mid} ${y2}, ${x2} ${y2}`;
            })();
        edges.push({ from, to, d });
  };
  if (pairs === null) {
    for (let i = 0; i + 1 < stages.length; i++) {
      for (const from of placed.filter((p) => p.stage === i)) {
        for (const to of placed.filter((p) => p.stage === i + 1)) link(from, to);
      }
    }
  } else {
    for (const [fromId, toId] of pairs) {
      const from = placed.find((p) => p.step.id === fromId);
      const to = placed.find((p) => p.step.id === toId);
      if (from && to) link(from, to);
    }
  }
  return {
    placed,
    edges,
    width: vertical ? crossSize : mainSize,
    height: vertical ? mainSize : crossSize,
  };
}
