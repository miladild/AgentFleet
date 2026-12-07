/** What the user picked in the theme switch: one of the two themes, or whatever the system is set to. */
export type ThemeChoice = "dark" | "light" | "system";

/** The theme the page is drawn in once "system" is settled. */
export type ResolvedTheme = "dark" | "light";

/** The localStorage key that keeps the user's theme choice in this browser. */
export const THEME_STORAGE_KEY = "agent-fleet.theme.v1";

/** The choice used when nothing is stored: the dark look the web UI has always had. */
export const DEFAULT_THEME_CHOICE: ThemeChoice = "dark";

/** The choices in the order the switch shows them. */
export const THEME_CHOICES: readonly ThemeChoice[] = ["light", "dark", "system"];

/** The event the page sends on itself after the theme changes, so parts drawn outside CSS (diagrams) redraw. */
export const THEME_CHANGED_EVENT = "fleet:theme-changed";

/** A stored value read back as a choice; anything missing or unknown falls back to the default. */
export function parseThemeChoice(value: unknown): ThemeChoice {
  return value === "dark" || value === "light" || value === "system" ? value : DEFAULT_THEME_CHOICE;
}

/** The theme to draw for a choice, given whether the system currently prefers dark. */
export function resolveTheme(choice: ThemeChoice, systemPrefersDark: boolean): ResolvedTheme {
  if (choice === "system") return systemPrefersDark ? "dark" : "light";
  return choice;
}

/**
 * The script that runs in the page head before anything is painted: it reads the stored choice, settles "system"
 * against the browser's colour-scheme preference, and marks <html> with the theme (data-theme, plus the "dark" class
 * the chat component's own styles key on). Kept free of imports so it can be inlined as text.
 */
export function themeInitScript(): string {
  const key = JSON.stringify(THEME_STORAGE_KEY);
  const fallback = JSON.stringify(DEFAULT_THEME_CHOICE);
  return (
    "(function(){var c=" + fallback + ";" +
    "try{var s=localStorage.getItem(" + key + ");if(s===\"dark\"||s===\"light\"||s===\"system\")c=s}catch(e){}" +
    "var t=c;if(c===\"system\"){t=\"dark\";try{t=window.matchMedia(\"(prefers-color-scheme: dark)\").matches?\"dark\":\"light\"}catch(e){}}" +
    "var h=document.documentElement;h.setAttribute(\"data-theme\",t);h.setAttribute(\"data-theme-choice\",c);" +
    "if(t===\"dark\")h.classList.add(\"dark\");else h.classList.remove(\"dark\")})()"
  );
}
