/** How a block of tool output reads: plain, a success, a failure, or a warning. Colour is used only for these states. */
export type ToolTone = "plain" | "ok" | "bad" | "warn";

/**
 * A compact card for one tool call: a one-line header with the tool's label and a short detail, then the renderer's own
 * content. The header is the summary of a details element, so the card can be folded to its line; it starts open.
 */
export function ToolFrame({
  label,
  detail,
  children,
}: {
  label: string;
  detail: string;
  children?: React.ReactNode;
}) {
  return (
    <details className="tool-card" open>
      <summary className="tool-card-head">
        <span className="tool-card-label">{label}</span>
        <span className="tool-card-detail">{detail}</span>
      </summary>
      {children}
    </details>
  );
}

/** A scrollable monospace block for command or tool output, so long text stays inside its card. */
export function CodeBlock({ text }: { text: string }) {
  return (
    <pre className="tool-code">
      <code>{text}</code>
    </pre>
  );
}

/** A short block of output under the code, in the colour of its state. */
export function ToolOutput({ text, tone = "plain" }: { text: string; tone?: ToolTone }) {
  return <div className={`tool-out tool-out-${tone}`}>{text}</div>;
}
