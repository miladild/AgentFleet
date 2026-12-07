import type { Metadata } from "next";

import { CopilotKit } from "@copilotkit/react-core/v2";
import { ApprovalPrompts } from "@/components/approvals/ApprovalPrompts";
import { themeInitScript } from "@/components/theme/themeModel";
import "../globals.css";
import "@copilotkit/react-core/v2/styles.css";
import "./themes.css";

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
    // Drawn dark on the server; the head script switches <html> to the stored theme before the first paint, which is
    // why React is told not to warn about the attributes it changed.
    <html lang="en" className="dark" data-theme="dark" data-theme-choice="dark" suppressHydrationWarning>
      <head>
        <script dangerouslySetInnerHTML={{ __html: themeInitScript() }} />
      </head>
      <body className="antialiased" suppressHydrationWarning>
        <CopilotKit runtimeUrl="/api/copilotkit" useSingleEndpoint={false}>
          {children}
        </CopilotKit>
        <ApprovalPrompts />
      </body>
    </html>
  );
}
