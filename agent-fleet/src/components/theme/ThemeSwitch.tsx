"use client";

import { SegmentedControl, type SegmentOption } from "../ui/SegmentedControl";
import { THEME_CHOICES, type ThemeChoice } from "./themeModel";
import { useThemeChoice } from "./useTheme";

const OPTIONS: Record<ThemeChoice, Omit<SegmentOption<ThemeChoice>, "value">> = {
  light: { label: "Light theme", title: "Light theme", icon: "sun" },
  dark: { label: "Dark theme", title: "Dark theme", icon: "moon" },
  system: { label: "System theme", title: "Follow the system's light or dark setting", icon: "monitor" },
};

/** The small light / dark / system switch. The choice is kept in this browser. */
export function ThemeSwitch({ className }: { className?: string }) {
  const [choice, setChoice] = useThemeChoice();
  return (
    <SegmentedControl
      label="Colour theme"
      iconsOnly
      className={className}
      value={choice}
      options={THEME_CHOICES.map((value) => ({ value, ...OPTIONS[value] }))}
      onChange={setChoice}
    />
  );
}
