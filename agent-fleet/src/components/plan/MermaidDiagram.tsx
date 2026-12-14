"use client";

import { useEffect, useRef, useState } from "react";
import { useResolvedTheme } from "../theme/useTheme";

/** Renders Mermaid source as an SVG in the browser. mermaid is loaded on demand so it adds
 * nothing to the page until a diagram is actually shown. A diagram that does not parse
 * shows its source and the parser's message instead of a broken picture. It is drawn in
 * Mermaid's own theme for the page's light or dark look, and drawn again when that changes. */
export function MermaidDiagram({ code }: { code: string }) {
  const container = useRef<HTMLDivElement>(null);
  const [error, setError] = useState<string | null>(null);
  const theme = useResolvedTheme();

  useEffect(() => {
    let cancelled = false;
    setError(null);

    (async () => {
      try {
        const mermaid = (await import("mermaid")).default;
        mermaid.initialize({ startOnLoad: false, theme: theme === "light" ? "default" : "dark", securityLevel: "strict" });
        // parse() throws without touching the page; render() on bad input leaves an error
        // graphic behind in the document.
        await mermaid.parse(code);
        const { svg } = await mermaid.render(`mmd-${Math.random().toString(36).slice(2)}`, code);
        if (!cancelled && container.current) container.current.innerHTML = svg;
      } catch (e) {
        if (!cancelled) setError(e instanceof Error ? e.message : String(e));
      }
    })();

    return () => {
      cancelled = true;
    };
  }, [code, theme]);

  if (error) {
    return (
      <div className="plan-diagram-error">
        <div className="plan-ev-bad">This diagram could not be drawn: {error.split("\n")[0]}</div>
        <pre>{code}</pre>
      </div>
    );
  }

  return <div ref={container} className="plan-diagram" />;
}
