import type { Metadata } from "next";

import { CopilotKit } from "@copilotkit/react-core/v2";
import { ApprovalPrompts } from "@/components/approvals/ApprovalPrompts";
import "../globals.css";
import "@copilotkit/react-core/v2/styles.css";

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
    <html lang="en" className="dark">
      <body className="antialiased" suppressHydrationWarning>
        <CopilotKit runtimeUrl="/api/copilotkit" useSingleEndpoint={false}>
          {children}
        </CopilotKit>
        <ApprovalPrompts />
      </body>
    </html>
  );
}
