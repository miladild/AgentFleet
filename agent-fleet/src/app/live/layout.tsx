import type { Metadata } from "next";
import { JetBrains_Mono } from "next/font/google";
import { ApprovalPrompts } from "@/components/approvals/ApprovalPrompts";
import { LIVE_THEME_SCRIPT } from "@/components/live/liveTheme";
import "../globals.css";
import "@/components/live/live.css";
// The newer looks, one file each, after live.css so their blocks win over the default tokens.
import "@/components/live/themes/terminal.css";
import "@/components/live/themes/nord.css";
import "@/components/live/themes/solar.css";
import "@/components/live/themes/blueprint.css";
import "@/components/live/themes/sakura.css";
import "@/components/live/themes/graphite.css";

// Omarchy's own font. next/font serves it from this server, so the page makes no request to the internet.
const mono = JetBrains_Mono({ subsets: ["latin"], variable: "--live-font", display: "swap" });

/** Browser title and description for the live view. */
export const metadata: Metadata = {
  title: "Fleet live",
  description: "A plan as it runs across your machines.",
};

/**
 * Root layout for the live view. It is a document of its own because the view only reads the fleet's API, so it loads
 * without the chat's framework. It also shows the approval prompts, so a waiting tool call can be answered from here.
 */
export default function LiveLayout({ children }: { children: React.ReactNode }) {
  return (
    <html lang="en" className={`dark ${mono.variable}`} suppressHydrationWarning>
      <head>
        {/* Sets the saved theme before the first paint, so there is no flash of the default look. */}
        <script dangerouslySetInnerHTML={{ __html: LIVE_THEME_SCRIPT }} />
      </head>
      <body className="antialiased" suppressHydrationWarning>
        {children}
        <ApprovalPrompts />
      </body>
    </html>
  );
}
