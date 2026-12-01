"use client";

import { useState } from "react";

/** A command to copy, with a Copy button that says Copied for a moment. */
export function CopyCommand({ command }: { command: string }) {
  const [copied, setCopied] = useState(false);
  return (
    <div className="flex items-start gap-2 bg-neutral-950 border border-neutral-800 rounded px-2 py-1.5">
      <code className="flex-1 text-[11px] text-neutral-200 font-mono whitespace-pre-wrap break-all">{command}</code>
      <button
        type="button"
        onClick={() => {
          void navigator.clipboard?.writeText(command).then(() => {
            setCopied(true);
            setTimeout(() => setCopied(false), 1500);
          });
        }}
        className="shrink-0 text-[11px] text-sky-400 hover:underline"
      >
        {copied ? "Copied" : "Copy"}
      </button>
    </div>
  );
}
