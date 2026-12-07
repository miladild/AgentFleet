"use client";

import type { ReactNode } from "react";
import { THEME_CHOICES, type ThemeChoice } from "./themeModel";
import { useThemeChoice } from "./useTheme";

const ICON_PROPS = {
  width: 16,
  height: 16,
  viewBox: "0 0 24 24",
  fill: "none",
  stroke: "currentColor",
  strokeWidth: 2,
  strokeLinecap: "round" as const,
  strokeLinejoin: "round" as const,
  "aria-hidden": true,
};

const OPTIONS: Record<ThemeChoice, { label: string; title: string; icon: ReactNode }> = {
  light: {
    label: "Light theme",
    title: "Light theme",
    icon: (
      <svg {...ICON_PROPS}>
        <circle cx="12" cy="12" r="4" />
        <path d="M12 2v2M12 20v2M4.93 4.93l1.41 1.41M17.66 17.66l1.41 1.41M2 12h2M20 12h2M4.93 19.07l1.41-1.41M17.66 6.34l1.41-1.41" />
      </svg>
    ),
  },
  dark: {
    label: "Dark theme",
    title: "Dark theme",
    icon: (
      <svg {...ICON_PROPS}>
        <path d="M21 12.79A9 9 0 1 1 11.21 3 7 7 0 0 0 21 12.79z" />
      </svg>
    ),
  },
  system: {
    label: "System theme",
    title: "Follow the system's light or dark setting",
    icon: (
      <svg {...ICON_PROPS}>
        <rect x="2" y="3" width="20" height="14" rx="2" />
        <path d="M8 21h8M12 17v4" />
      </svg>
    ),
  },
};

/** The small light / dark / system switch in the top button row. The choice is kept in this browser. */
export function ThemeSwitch() {
  const [choice, setChoice] = useThemeChoice();

  return (
    <div role="group" aria-label="Colour theme" className="flex items-center gap-0.5 rounded-full p-0.5 bg-neutral-800 border border-neutral-700">
      {THEME_CHOICES.map((option) => {
        const { label, title, icon } = OPTIONS[option];
        const selected = option === choice;
        return (
          <button
            key={option}
            type="button"
            aria-label={label}
            aria-pressed={selected}
            title={title}
            onClick={() => setChoice(option)}
            className={`w-7.5 h-7.5 flex items-center justify-center rounded-full transition-colors focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-sky-400 ${
              selected ? "bg-neutral-700 text-neutral-100" : "text-neutral-400 hover:text-neutral-100 hover:bg-neutral-700/60"
            }`}
          >
            {icon}
          </button>
        );
      })}
    </div>
  );
}
