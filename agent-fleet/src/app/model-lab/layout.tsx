import type { Metadata } from "next";
import { themeInitScript } from "@/components/theme/themeModel";
import "@/components/model-lab/modelLab.css";
import "../globals.css";
import "../(chat)/tokens.css";
import "../(chat)/themes.css";
import "../(chat)/ui.css";

/** Browser title and description for the model lab. */
export const metadata: Metadata = {
  title: "Model lab",
  description: "Make variants of the models on your machines and see which settings reach plan runs.",
};

/**
 * Root layout for the model lab. Like the live view it is a document of its own: it loads the shared controls and
 * tokens, and not the chat's framework. The theme script sets the saved light or dark look before the first paint.
 */
export default function ModelLabLayout({ children }: { children: React.ReactNode }) {
  return (
    <html lang="en" className="dark" data-theme="dark" data-theme-choice="dark" suppressHydrationWarning>
      <head>
        <script dangerouslySetInnerHTML={{ __html: themeInitScript() }} />
      </head>
      <body className="antialiased" suppressHydrationWarning>
        {children}
      </body>
    </html>
  );
}
