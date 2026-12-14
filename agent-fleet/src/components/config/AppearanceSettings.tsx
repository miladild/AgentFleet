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
    <section aria-labelledby="appearance-chat-title" className="cfg-section">
      <div>
        <h3 id="appearance-chat-title" className="cfg-heading">
          Chat
        </h3>
        <p className="cfg-lead">
          Light or dark for this chat page. System follows the light or dark setting of this computer. The choice is kept in
          this browser.
        </p>
      </div>
      <div role="radiogroup" aria-labelledby="appearance-chat-title" className="cfg-seg">
        {THEME_CHOICES.map((option) => {
          const selected = option === choice;
          return (
            <label key={option} className={`cfg-seg-option${selected ? " cfg-seg-option-on" : ""}`}>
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
    <section aria-labelledby="appearance-live-title" className="cfg-section">
      <div>
        <h3 id="appearance-live-title" className="cfg-heading">
          Live view
        </h3>
        <p className="cfg-lead">
          Sets the look of the live runner page (/live). The choice is kept in this browser, and an open live view in another
          tab follows it.
        </p>
      </div>
      <div role="radiogroup" aria-labelledby="appearance-live-title" className="cfg-looks">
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
      className={`cfg-look${selected ? " cfg-look-on" : ""}`}
    >
      <input
        type="radio"
        name="live-theme"
        value={id}
        checked={selected}
        onChange={() => onSelect(id)}
        className="sr-only"
      />
      <span aria-hidden="true" className="cfg-look-swatch" style={{ background }}>
        {accents.slice(0, BAR_WIDTHS.length).map((colour, index) => (
          <span key={index} className="block h-2 rounded-sm" style={{ background: colour, width: BAR_WIDTHS[index] }} />
        ))}
      </span>
      <span className="flex items-center justify-between gap-2">
        <span className="cfg-look-name">
          {label}
          <span className="cfg-look-tone">{tone === "dark" ? "Dark" : "Light"}</span>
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
            className="shrink-0 text-ui-text"
          >
            <path d="M20 6 9 17l-5-5" />
          </svg>
        )}
      </span>
      <span className="cfg-look-hint">{hint}</span>
    </label>
  );
}
