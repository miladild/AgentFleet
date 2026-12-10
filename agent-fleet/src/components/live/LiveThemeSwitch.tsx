import { useEffect, useId, useLayoutEffect, useRef, useState, type KeyboardEvent } from "react";
import { LIVE_THEMES } from "./liveTheme";
import { nextIndex, themeMenuOrder } from "./liveThemeMenu";
import { useLiveTheme } from "./useLiveTheme";

type Theme = (typeof LIVE_THEMES)[number];

const GROUPS = [
  { tone: "dark", heading: "Dark" },
  { tone: "light", heading: "Light" },
] as const;

/** Four colour blocks: the look's background, then its three accents. */
function Swatch({ colours }: { colours: readonly string[] }) {
  return (
    <span className="live-theme-swatch" aria-hidden="true">
      {colours.map((colour, index) => (
        <span key={index} style={{ background: colour }} />
      ))}
    </span>
  );
}

/**
 * The look picker in the live view's bar: a button that shows the current look, and a popup listing every look, grouped
 * by tone. The popup is a listbox: the arrows, Home and End move the highlight, Enter or Space choose, Escape closes and
 * returns focus to the button, and Tab closes. Its position is fixed to the viewport from the button's rectangle, so
 * the overflow of the bar and of the live view cannot clip it. The choice is kept in this browser.
 */
export function LiveThemeSwitch() {
  const [theme, choose] = useLiveTheme();
  const [open, setOpen] = useState(false);
  const [active, setActive] = useState(0);
  const [place, setPlace] = useState<{ top: number; right: number; maxHeight: number } | null>(null);
  const wrapRef = useRef<HTMLDivElement>(null);
  const buttonRef = useRef<HTMLButtonElement>(null);
  const optionRefs = useRef<(HTMLDivElement | null)[]>([]);
  const listId = useId();
  const order = themeMenuOrder(LIVE_THEMES);
  const current = LIVE_THEMES.find((item) => item.id === theme) ?? LIVE_THEMES[0];

  function openMenu() {
    setActive(Math.max(0, order.findIndex((item) => item.id === theme)));
    setOpen(true);
  }

  function closeMenu(returnFocus: boolean) {
    setOpen(false);
    if (returnFocus) buttonRef.current?.focus();
  }

  function pick(item: Theme) {
    choose(item.id);
    closeMenu(true);
  }

  // Place the popup under the button, right-aligned, before the first paint; keep it there on resize and scroll.
  useLayoutEffect(() => {
    if (!open) return;
    const locate = () => {
      const button = buttonRef.current;
      if (!button) return;
      const rect = button.getBoundingClientRect();
      const top = rect.bottom + 6;
      setPlace({
        top,
        right: Math.max(8, document.documentElement.clientWidth - rect.right),
        maxHeight: Math.max(160, window.innerHeight - top - 8),
      });
    };
    locate();
    window.addEventListener("resize", locate);
    window.addEventListener("scroll", locate, true);
    return () => {
      window.removeEventListener("resize", locate);
      window.removeEventListener("scroll", locate, true);
    };
  }, [open]);

  // Opening moves focus to the current look; the highlight follows the arrows.
  useEffect(() => {
    if (open) optionRefs.current[active]?.focus();
  }, [open, active]);

  // A press outside the picker closes the popup without moving focus.
  useEffect(() => {
    if (!open) return;
    const onPointerDown = (event: PointerEvent) => {
      if (!wrapRef.current?.contains(event.target as Node)) setOpen(false);
    };
    document.addEventListener("pointerdown", onPointerDown);
    return () => document.removeEventListener("pointerdown", onPointerDown);
  }, [open]);

  function onListKeyDown(event: KeyboardEvent<HTMLDivElement>) {
    switch (event.key) {
      case "ArrowDown":
      case "ArrowUp":
      case "Home":
      case "End":
        event.preventDefault();
        setActive(nextIndex(active, event.key, order.length));
        return;
      case "Enter":
      case " ":
        event.preventDefault();
        pick(order[active]);
        return;
      case "Escape":
        event.preventDefault();
        event.stopPropagation();
        closeMenu(true);
        return;
      case "Tab":
        // No preventDefault: focus closes the popup and moves on from the button, as it would from any control.
        closeMenu(true);
        return;
    }
  }

  return (
    <div ref={wrapRef} className="mod live-theme">
      <button
        ref={buttonRef}
        type="button"
        className="live-theme-button"
        aria-haspopup="listbox"
        aria-expanded={open}
        aria-controls={open ? listId : undefined}
        aria-label={`Look of the live view: ${current.label}`}
        title="Look of the live view"
        onClick={() => (open ? closeMenu(false) : openMenu())}
        onKeyDown={(event) => {
          if (event.key === "ArrowDown" && !open) {
            event.preventDefault();
            openMenu();
          }
        }}
      >
        <span aria-hidden="true">◐</span>
        <span className="live-theme-label hide-narrow">{current.label}</span>
        <Swatch colours={current.swatch} />
      </button>
      {open && (
        <div
          id={listId}
          role="listbox"
          aria-label="Look of the live view"
          className="live-theme-menu"
          style={place ? { top: place.top, right: place.right, maxHeight: place.maxHeight } : undefined}
          onKeyDown={onListKeyDown}
        >
          {GROUPS.map(({ tone, heading }) => {
            const rows = order.map((item, index) => ({ item, index })).filter(({ item }) => item.tone === tone);
            if (rows.length === 0) return null;
            return (
              <div key={tone} role="group" aria-labelledby={`${listId}-${tone}`}>
                <div id={`${listId}-${tone}`} className="live-theme-group">
                  {heading}
                </div>
                {rows.map(({ item, index }) => {
                  const selected = item.id === theme;
                  return (
                    <div
                      key={item.id}
                      ref={(element) => {
                        optionRefs.current[index] = element;
                      }}
                      role="option"
                      aria-selected={selected}
                      tabIndex={-1}
                      className="live-theme-option"
                      onClick={() => pick(item)}
                    >
                      <span className="live-theme-check" aria-hidden="true">{selected ? "✓" : ""}</span>
                      <Swatch colours={item.swatch} />
                      <span className="live-theme-text">
                        <span className="live-theme-name">{item.label}</span>
                        <span className="live-theme-hint">{item.hint}</span>
                      </span>
                    </div>
                  );
                })}
              </div>
            );
          })}
        </div>
      )}
    </div>
  );
}
