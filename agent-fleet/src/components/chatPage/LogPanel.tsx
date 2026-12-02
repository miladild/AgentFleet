import { useEffect, useRef, useState } from "react";
import { getResponse } from "@/components/shared/apiClient";
import { usePolling } from "@/components/shared/usePolling";

type LogTail = { file: string | null; lines: string[] };

/** The Logs button and the panel that shows the tail of the backend's request log, refreshed every 3 seconds while it is open. */
export function LogPanel() {
  const [open, setOpen] = useState(false);
  const [tail, setTail] = useState<LogTail | null>(null);
  const preRef = useRef<HTMLPreElement>(null);

  usePolling(() => {
    getResponse("/api/logs?lines=150")
      .then((res) => res.json())
      .then(setTail)
      .catch(() => {});
  }, 3000, { enabled: open });

  useEffect(() => {
    if (preRef.current) {
      preRef.current.scrollTop = preRef.current.scrollHeight;
    }
  }, [tail]);

  return (
    <>
      <button
        type="button"
        onClick={() => setOpen(true)}
        title="View the backend's request log"
        className="absolute top-4 left-16 rounded-full px-4 py-2 text-sm font-medium bg-neutral-800 text-neutral-300 border border-neutral-700 hover:bg-neutral-700 transition-colors"
      >
        Logs
      </button>

      {open && (
        <div
          className="fixed inset-y-0 left-0 right-[420px] z-50 flex items-center justify-center bg-black/60 p-6"
          onClick={() => setOpen(false)}
        >
          <div
            className="bg-neutral-900 text-neutral-100 rounded-lg max-w-3xl w-full h-[80vh] p-6 flex flex-col"
            onClick={(e) => e.stopPropagation()}
          >
            <div className="flex items-center justify-between mb-3 shrink-0">
              <h2 className="text-sm font-medium text-neutral-300">
                Backend log{tail?.file ? `: ${tail.file}` : ""}
              </h2>
              <button
                type="button"
                onClick={() => setOpen(false)}
                className="text-neutral-400 hover:text-neutral-100"
              >
                Close
              </button>
            </div>
            <pre
              ref={preRef}
              className="text-xs font-mono text-neutral-300 whitespace-pre-wrap overflow-y-auto flex-1 bg-neutral-950 rounded p-3 border border-neutral-800"
            >
              {tail === null
                ? "Loading..."
                : tail.lines.length === 0
                  ? "No log entries yet."
                  : tail.lines.join("\n")}
            </pre>
          </div>
        </div>
      )}
    </>
  );
}
