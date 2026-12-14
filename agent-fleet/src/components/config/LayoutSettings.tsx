"use client";

import { LAYOUT_CHOICES } from "../layout/layoutModel";
import { useLayoutChoice } from "../layout/useLayout";

/** How the chat page is arranged; the choice applies at once and is kept in this browser. */
export function LayoutSettings() {
  const [layout, setLayout] = useLayoutChoice();
  return (
    <section aria-labelledby="appearance-layout-title" className="space-y-3">
      <div>
        <h3 id="appearance-layout-title" className="text-xs uppercase tracking-wide text-neutral-500 mb-1">
          Layout
        </h3>
        <p className="text-xs text-neutral-500">How the chat page is arranged. The choice is kept in this browser.</p>
      </div>
      <div role="radiogroup" aria-labelledby="appearance-layout-title" className="grid gap-2 sm:grid-cols-3">
        {LAYOUT_CHOICES.map(({ id, label, hint }) => (
          <label
            key={id}
            className={`flex flex-col gap-1 p-3 rounded-lg border cursor-pointer has-[input:focus-visible]:ring-2 has-[input:focus-visible]:ring-ui-focus ${
              id === layout ? "border-ui-ink ring-1 ring-ui-ink" : "border-ui-line hover:border-ui-line-strong"
            }`}
          >
            <span className="flex items-center gap-2 text-sm text-ui-text">
              <input type="radio" name="chat-layout" value={id} checked={id === layout} onChange={() => setLayout(id)} />
              {label}
            </span>
            <span className="text-xs text-ui-muted">{hint}</span>
          </label>
        ))}
      </div>
    </section>
  );
}
