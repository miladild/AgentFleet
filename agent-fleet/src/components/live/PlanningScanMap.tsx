import { memo, useEffect, useLayoutEffect, useRef, useState } from "react";
import { useDashMarch } from "./useDashMarch";
import { useReducedMotion } from "./liveHelpers";
import { CX, CY, H, RINGS, SLOTS, W, type Target, type TargetKind } from "./planningTargets";

const KIND_GLYPH: Record<TargetKind, string> = { file: "▤", folder: "▸", search: "⌕", web: "◍", blocked: "⛔", decision: "◆", tool: "⚙" };

/** The radar-style map of what the model that writes the plan is looking at: the files, folders, searches and pages it has touched, drawn around its own node. */
export const ScanMap = memo(function ScanMap({
  targets,
  latest,
  node,
  model,
  color,
  state,
  since,
  working,
}: {
  targets: Target[];
  latest: number;
  node: string;
  model: string;
  color: string;
  state: string;
  since: number | null;
  working: boolean;
}) {
  const box = useRef<HTMLDivElement>(null);
  const [size, setSize] = useState({ width: W, height: H });
  useLayoutEffect(() => {
    const element = box.current;
    if (!element) return;
    const observer = new ResizeObserver(([entry]) => setSize({ width: entry.contentRect.width, height: entry.contentRect.height }));
    observer.observe(element);
    return () => observer.disconnect();
  }, []);
  const reducedMotion = useReducedMotion();
  useDashMarch(box, ".ray.hot", !reducedMotion && targets.some((target) => target.lastId === latest));
  const scale = Math.max(0.35, Math.min(1.1, (size.width - 8) / W, (size.height - 8) / H));

  return (
    <div className="live-stage" ref={box}>
      <div style={{ width: W * scale, height: H * scale, margin: "0 auto" }}>
        <div className={`live-scan${working ? " working" : ""}`} style={{ width: W, height: H, transform: `scale(${scale})`, ["--m" as string]: color }}>
          <div className="radar" aria-hidden="true">
            <i />
          </div>
          <svg width={W} height={H} aria-hidden="true">
            {RINGS.map((ring) => (
              <ellipse key={ring.rx} className="orbit" cx={CX} cy={CY} rx={ring.rx} ry={ring.ry} />
            ))}
            {targets.map((target) => (
              <line
                key={target.key}
                className={`ray${target.lastId === latest ? " hot" : ""}`}
                x1={CX}
                y1={CY}
                x2={SLOTS[target.slot].x}
                y2={SLOTS[target.slot].y}
              />
            ))}
          </svg>
          {targets.map((target) => (
            <div
              key={target.key}
              className={`live-target ${target.kind}${target.lastId === latest ? " latest" : ""}`}
              style={{ left: SLOTS[target.slot].x, top: SLOTS[target.slot].y }}
              title={`${target.full}${target.count > 1 ? ` (${target.count} times)` : ""}`}
            >
              <span className="g">{KIND_GLYPH[target.kind]}</span>
              {target.label}
              {target.count > 1 && <small>×{target.count}</small>}
            </div>
          ))}
          <div className="live-planner" style={{ left: CX, top: CY }}>
            <div className="live-core big">
              <i />
              <i />
              <b />
            </div>
            <b className="who">{node}</b>
            <small>{model}</small>
            <span className="state">
              {state}
              {since !== null && <Elapsed since={since} />}
            </span>
          </div>
        </div>
      </div>
    </div>
  );
});

// Seconds since the model call started, ticking on its own so nothing else redraws every second.
function Elapsed({ since }: { since: number }) {
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    const timer = setInterval(() => setNow(Date.now()), 1000);
    return () => clearInterval(timer);
  }, []);
  return <> · {Math.max(0, Math.round((now - since) / 1000))} s</>;
}
