"use client";

import { LIVE_THEMES, type LiveThemeId } from "../live/liveTheme";
import { useLiveTheme } from "../live/useLiveTheme";
import { LayoutSettings } from "./LayoutSettings";
import { THEME_CHOICES, type ThemeChoice } from "../theme/themeModel";
import { useThemeChoice } from "../theme/useTheme";

const CHAT_THEME_LABELS: Record<ThemeChoice, string> = { light: "Light", dark: "Dark", system: "System" };

/** The bar widths of a live look's preview, one per accent colour. */
const BAR_WIDTHS = ["70%", "50%", "85%"] as const;

/** Appearance tab: the theme and layout of the chat page, and the look of the live runner view. */
export function AppearanceSettings() {
  return (
    <div className="flex flex-col gap-8">
      <ChatThemeSection />
      <LayoutSettings />
      <LiveThemeSection />
    </div>
  );
}

// The chat page's theme as a segmented radio group; the choice applies at once and is kept in this browser.
function ChatThemeSection() {
  const [choice, setChoice] = useThemeChoice();
  return (
    <section aria-labelledby="appearance-chat-title" className="space-y-3">
      <div>
        <h3 id="appearance-chat-title" className="text-xs uppercase tracking-wide text-neutral-500 mb-1">
          Chat
        </h3>
        <p className="text-xs text-neutral-500">
          Light or dark for this chat page. System follows the light or dark setting of this computer. The choice is kept in
          this browser.
        </p>
      </div>
      <div
        role="radiogroup"
        aria-labelledby="appearance-chat-title"
        className="inline-flex gap-0.5 rounded-md p-0.5 bg-neutral-800 border border-neutral-700"
      >
        {THEME_CHOICES.map((option) => {
          const selected = option === choice;
          return (
            <label
              key={option}
              className={`relative inline-flex items-center justify-center min-h-11 min-w-24 px-4 rounded text-xs cursor-pointer transition-colors has-[input:focus-visible]:ring-2 has-[input:focus-visible]:ring-sky-400 ${
                selected ? "bg-neutral-700 text-neutral-100" : "text-neutral-400 hover:text-neutral-100 hover:bg-neutral-700/60"
              }`}
            >
              <input
                type="radio"
                name="chat-theme"
                value={option}
                checked={selected}
                onChange={() => setChoice(option)}
                className="sr-only"
              />
              {CHAT_THEME_LABELS[option]}
            </label>
          );
        })}
      </div>
    </section>
  );
}

// The live view's look as a grid of selectable cards; the choice is the same one the live view's own picker sets.
function LiveThemeSection() {
  const [theme, setTheme] = useLiveTheme();
  return (
    <section aria-labelledby="appearance-live-title" className="space-y-3">
      <div>
        <h3 id="appearance-live-title" className="text-xs uppercase tracking-wide text-neutral-500 mb-1">
          Live view
        </h3>
        <p className="text-xs text-neutral-500">
          Sets the look of the live runner page (/live). The choice is kept in this browser, and an open live view in another
          tab follows it.
        </p>
      </div>
      <div role="radiogroup" aria-labelledby="appearance-live-title" className="grid grid-cols-2 lg:grid-cols-3 gap-3">
        {LIVE_THEMES.map((item) => (
          <LiveThemeCard
            key={item.id}
            id={item.id}
            label={item.label}
            tone={item.tone}
            hint={item.hint}
            swatch={item.swatch}
            selected={item.id === theme}
            onSelect={setTheme}
          />
        ))}
      </div>
      <a
        href="/live"
        target="_blank"
        rel="noopener"
        className="inline-flex items-center min-h-11 text-xs text-sky-400 hover:underline rounded focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-sky-400"
      >
        Open the live view
      </a>
    </section>
  );
}

/** One live look as a selectable card: a mini preview from its swatch, its name, a Dark or Light tag, and its hint. */
function LiveThemeCard({
  id,
  label,
  tone,
  hint,
  swatch,
  selected,
  onSelect,
}: {
  id: LiveThemeId;
  label: string;
  tone: "dark" | "light";
  hint: string;
  swatch: readonly string[];
  selected: boolean;
  onSelect: (id: LiveThemeId) => void;
}) {
  const [background, ...accents] = swatch;
  return (
    <label
      className={`flex flex-col gap-2 min-h-11 p-2 rounded-lg border cursor-pointer transition-colors has-[input:focus-visible]:ring-2 has-[input:focus-visible]:ring-sky-400 ${
        selected ? "border-sky-400 ring-2 ring-sky-400 bg-neutral-800/60" : "border-neutral-700 hover:border-neutral-500"
      }`}
    >
      <input
        type="radio"
        name="live-theme"
        value={id}
        checked={selected}
        onChange={() => onSelect(id)}
        className="sr-only"
      />
      <span aria-hidden="true" className="flex flex-col justify-center gap-1.5 h-16 rounded-md p-2.5" style={{ background }}>
        {accents.slice(0, BAR_WIDTHS.length).map((colour, index) => (
          <span key={index} className="block h-2 rounded-sm" style={{ background: colour, width: BAR_WIDTHS[index] }} />
        ))}
      </span>
      <span className="flex items-center justify-between gap-2">
        <span className="flex items-center gap-2 text-xs text-neutral-200">
          {label}
          <span className="text-[10px] uppercase tracking-wide text-neutral-400 border border-neutral-700 rounded px-1.5 py-0.5">
            {tone === "dark" ? "Dark" : "Light"}
          </span>
        </span>
        {selected && (
          <svg
            width="16"
            height="16"
            viewBox="0 0 24 24"
            fill="none"
            stroke="currentColor"
            strokeWidth={2.5}
            strokeLinecap="round"
            strokeLinejoin="round"
            aria-hidden="true"
            className="shrink-0 text-sky-400"
          >
            <path d="M20 6 9 17l-5-5" />
          </svg>
        )}
      </span>
      <span className="text-[11px] text-neutral-500">{hint}</span>
    </label>
  );
}
