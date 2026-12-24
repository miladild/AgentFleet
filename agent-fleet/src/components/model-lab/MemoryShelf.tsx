import { useId, type ReactNode } from "react";
import { cx, Pill } from "../ui";
import { gbText } from "./figures";
import { blockColour, partKey, shelfAmount, type Shelf } from "./memoryMapModel";
import type { MemoryPart } from "./recipe";

/**
 * One shelf: a bar that shows how full it is with a line where it ends, the parts as blocks to pick, and below them what the
 * picked block is. The bar repeats the blocks for the eye, so screen readers get the blocks and the amount only.
 */
export function MemoryShelf({
  shelf,
  picked,
  onPick,
  inUse,
  placedBy,
  note,
  empty,
  children,
}: {
  shelf: Shelf;
  picked: string | null;
  onPick: (key: string) => void;
  /** The blocks that a running job uses now. */
  inUse?: ReadonlySet<string>;
  /** Who decides what lies here, when it is not the lab. */
  placedBy?: string;
  note?: string | null;
  empty: string;
  /** The explanation of the picked block. */
  children: (part: MemoryPart) => ReactNode;
}) {
  const detailId = useId();
  const pickedPart = shelf.parts.find((part) => partKey(part) === picked);
  return (
    <section className={cx("lm-shelf", `lm-shelf-${shelf.id}`, shelf.over && "lm-shelf-over")} aria-label={shelf.name}>
      <div className="lm-shelf-head">
        <h3>{shelf.name}</h3>
        <span className="lm-muted">{shelf.term}</span>
        {placedBy && <Pill tone="blue">{placedBy}</Pill>}
        <span className="lm-shelf-amount">
          {shelfAmount(shelf)}
          {shelf.over && <b>, too much</b>}
        </span>
      </div>
      <p className="lm-muted">{shelf.about}</p>
      <ShelfBar shelf={shelf} picked={picked} onPick={onPick} />
      {shelf.parts.length === 0 ? (
        <p className="lm-muted">{empty}</p>
      ) : (
        <ul className="lm-blocks">
          {shelf.parts.map((part, index) => {
            const key = partKey(part);
            const open = key === picked;
            return (
              <li key={key}>
                <button
                  type="button"
                  id={blockId(key)}
                  className={cx("lm-block", `lm-fill-${blockColour(part.id)}`, open && "lm-block-open")}
                  aria-expanded={open}
                  aria-controls={open ? detailId : undefined}
                  onClick={() => onPick(key)}
                >
                  <span className="lm-block-number" aria-hidden="true">
                    {index + 1}
                  </span>
                  <span>
                    {part.label}
                    <small>
                      <span className="ml-sr-only">, </span>about {gbText(part.gb)}
                      {inUse?.has(key) && <b className="lm-in-use">in use now</b>}
                    </small>
                  </span>
                </button>
              </li>
            );
          })}
        </ul>
      )}
      {pickedPart && (
        <div id={detailId} className="lm-detail" role="group" aria-label={pickedPart.label}>
          {children(pickedPart)}
        </div>
      )}
      {note && <p className="lm-muted">{note}</p>}
    </section>
  );
}

/** The id of a block's button, so that the focus can go back to it. */
export function blockId(key: string): string {
  return `lm-block-${key}`;
}

/** Below this share of the bar a number does not fit in its piece. */
const NUMBER_SHARE = 0.06;

function ShelfBar({ shelf, picked, onPick }: { shelf: Shelf; picked: string | null; onPick: (key: string) => void }) {
  const percent = (gb: number) => `${(gb / shelf.scaleGb) * 100}%`;
  const limit = shelf.showsLimit ? shelf.holdsGb : null;
  return (
    <div className="lm-bar" aria-hidden="true">
      <div className="lm-bar-track">
        <span className="lm-bar-room" style={{ width: limit === null ? "100%" : percent(limit) }} />
        {shelf.parts.map((part, index) => (
          <span
            key={partKey(part)}
            className={cx("lm-piece", `lm-fill-${blockColour(part.id)}`, partKey(part) === picked && "lm-piece-open")}
            style={{ width: percent(part.gb) }}
            onClick={() => onPick(partKey(part))}
          >
            {part.gb / shelf.scaleGb >= NUMBER_SHARE && index + 1}
          </span>
        ))}
        {shelf.over && limit !== null && (
          <span className="lm-bar-over" style={{ left: percent(limit), width: percent(shelf.usedGb - limit) }} />
        )}
      </div>
      {limit !== null && (
        <span className="lm-limit" style={{ width: percent(limit) }}>
          <span>full at {gbText(limit)}</span>
        </span>
      )}
    </div>
  );
}
