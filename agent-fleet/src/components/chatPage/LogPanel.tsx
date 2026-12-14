"use client";

import type { LogTail } from "@/wire/live";
import { useEffect, useRef, useState } from "react";
import { openPanel, usePanel } from "../panels/panelStore";
import { getResponse } from "../shared/apiClient";
import { usePolling } from "../shared/usePolling";
import { Button } from "../ui/Button";
import { Sheet, SheetBody } from "../ui/Sheet";

/** Opens the tail of the backend's request log. */
export function LogsButton({ className }: { className?: string }) {
  return (
    <Button size="sm" variant="ghost" icon="terminal" className={className} title="View the backend's request log" onClick={() => openPanel("logs")}>
      Logs
    </Button>
  );
}

/** The panel with the tail of the backend's request log, refreshed every 3 seconds while it is open. */
export function LogsSheet() {
  const { open, zIndex, close } = usePanel("logs");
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
  }, [tail, open]);

  return (
    <Sheet
      open={open}
      onClose={close}
      zIndex={zIndex}
      title="Backend log"
      headerExtra={tail?.file && <span className="truncate font-mono text-xs text-ui-muted">{tail.file}</span>}
    >
      <SheetBody className="flex flex-col">
        <pre
          ref={preRef}
          className="text-xs font-mono whitespace-pre-wrap overflow-y-auto flex-1 bg-ui-surface-2 rounded-lg p-3 border border-ui-line"
        >
          {tail === null
            ? "Loading..."
            : tail.lines.length === 0
              ? "No log entries yet."
              : tail.lines.join("\n")}
        </pre>
      </SheetBody>
    </Sheet>
  );
}
