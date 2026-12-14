"use client";

import { LAYOUT_CHOICES, type LayoutChoice } from "../layout/layoutModel";
import { useLayoutChoice } from "../layout/useLayout";

/**
 * How the chat page is arranged; the choice applies at once and is kept in this browser.
 * Each card has a small schematic of its arrangement: the blocks are drawn by config.css, one class per layout.
 */
export function LayoutSettings() {
  const [layout, setLayout] = useLayoutChoice();
  return (
    <section aria-labelledby="appearance-layout-title" className="cfg-section">
      <div>
        <h3 id="appearance-layout-title" className="cfg-heading">
          Layout
        </h3>
        <p className="cfg-lead">How the chat page is arranged. The choice is kept in this browser.</p>
      </div>
      <div role="radiogroup" aria-labelledby="appearance-layout-title" className="cfg-layouts">
        {LAYOUT_CHOICES.map(({ id, label, hint }) => (
          <label key={id} className={`cfg-layout${id === layout ? " cfg-layout-on" : ""}`}>
            <LayoutPreview id={id} />
            <span className="cfg-layout-name">
              <input type="radio" name="chat-layout" value={id} checked={id === layout} onChange={() => setLayout(id)} />
              {label}
            </span>
            <span className="cfg-layout-hint">{hint}</span>
          </label>
        ))}
      </div>
    </section>
  );
}

/** A small schematic of an arrangement: plain blocks, no text, so it is hidden from assistive technology. */
function LayoutPreview({ id }: { id: LayoutChoice }) {
  return (
    <span aria-hidden="true" className={`cfg-layout-preview cfg-layout-preview-${id}`}>
      <i />
      <i />
      <i />
    </span>
  );
}
