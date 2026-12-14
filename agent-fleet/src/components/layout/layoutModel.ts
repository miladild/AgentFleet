/** How the chat page is arranged: three panes, one reading column, or an inbox of what needs the user. */
export type LayoutChoice = "workbench" | "focus" | "inbox";

/** The localStorage key that keeps the user's layout choice in this browser. */
export const LAYOUT_STORAGE_KEY = "agent-fleet.layout.v1";

/** The layout used when nothing is stored. */
export const DEFAULT_LAYOUT: LayoutChoice = "workbench";

/** The layouts in the order the settings show them. */
export const LAYOUT_CHOICES: readonly { id: LayoutChoice; label: string; hint: string }[] = [
  { id: "workbench", label: "Workbench", hint: "Sessions on the left, the chat in the middle, the fleet on the right." },
  { id: "focus", label: "Focus", hint: "One reading column, the fleet in a status line, sessions in a drawer." },
  { id: "inbox", label: "Inbox", hint: "Starts from what needs you: waiting plans, running work, results, then chats." },
];

/** A stored value read back as a layout; anything missing or unknown falls back to the default. */
export function parseLayout(value: unknown): LayoutChoice {
  return value === "workbench" || value === "focus" || value === "inbox" ? value : DEFAULT_LAYOUT;
}

/**
 * The script that runs in the page head before anything is painted: it marks <html> with the stored layout, so the
 * page knows which arrangement to expect from the first paint. Kept free of imports so it can be inlined as text.
 */
export function layoutInitScript(): string {
  const key = JSON.stringify(LAYOUT_STORAGE_KEY);
  const fallback = JSON.stringify(DEFAULT_LAYOUT);
  return (
    "(function(){var c=" + fallback + ";" +
    "try{var s=localStorage.getItem(" + key + ");if(s===\"workbench\"||s===\"focus\"||s===\"inbox\")c=s}catch(e){}" +
    "document.documentElement.setAttribute(\"data-layout\",c)})()"
  );
}
