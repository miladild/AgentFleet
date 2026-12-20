import type { Metadata } from "next";

import { CopilotKit } from "@copilotkit/react-core/v2";
import { ApprovalPrompts } from "@/components/approvals/ApprovalPrompts";
import { layoutInitScript } from "@/components/layout/layoutModel";
import { themeInitScript } from "@/components/theme/themeModel";
import "../globals.css";
import "@copilotkit/react-core/v2/styles.css";
import "./tokens.css";
import "./themes.css";
import "./ui.css";
import "./styles/chat.css";
import "./styles/home.css";
import "./styles/sessions.css";
import "./styles/inbox-lists.css";
import "./styles/fleet.css";
import "./styles/machines.css";
import "./styles/plan.css";
import "./styles/tools.css";
import "./styles/panels.css";
import "./styles/config.css";
import "./styles/workbench.css";
import "./styles/focus.css";
import "./styles/inbox.css";

/** The page title and description that Next writes into the document head. */
export const metadata: Metadata = {
  title: "Agent Fleet",
  description: "A coding assistant that runs on your own machines, each message routed to the one that fits.",
};

/**
 * The root layout: the page shell, the CopilotKit provider the chat talks through, and the approval prompts, which
 * stay on every page.
 */
export default function RootLayout({
  children,
}: Readonly<{
  children: React.ReactNode;
}>) {
  return (
    // Drawn dark on the server; the head script switches <html> to the stored theme and layout before the first
    // paint, which is why React is told not to warn about the attributes it changed.
    <html lang="en" className="dark" data-theme="dark" data-theme-choice="dark" data-layout="workbench" suppressHydrationWarning>
      <head>
        <script dangerouslySetInnerHTML={{ __html: themeInitScript() + ";" + layoutInitScript() }} />
      </head>
      <body className="antialiased" suppressHydrationWarning>
        {/* The chat library's floating inspector button would lie over the header controls. */}
        <CopilotKit runtimeUrl="/api/copilotkit" useSingleEndpoint={false} enableInspector={false}>
          {children}
        </CopilotKit>
        <ApprovalPrompts />
      </body>
    </html>
  );
}
