/** A bordered card for one tool call: a header with the tool's label and a short detail, then the renderer's own content. */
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
    <div className="my-2 rounded-md border border-neutral-800 bg-neutral-950 overflow-hidden text-sm">
      <div className="px-3 py-1.5 bg-neutral-900 text-neutral-400 flex items-center justify-between gap-2">
        <span className="font-medium text-neutral-300">{label}</span>
        <span className="truncate text-xs text-neutral-500">{detail}</span>
      </div>
      {children}
    </div>
  );
}

/** A scrollable monospace block for command or tool output, so long text stays inside its card. */
export function CodeBlock({ text }: { text: string }) {
  return (
    <pre className="px-3 py-2 overflow-x-auto text-xs text-neutral-200 whitespace-pre-wrap break-words max-h-72 overflow-y-auto">
      <code>{text}</code>
    </pre>
  );
}
