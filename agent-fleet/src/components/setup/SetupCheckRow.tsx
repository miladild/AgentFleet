import { BACKEND_UNREACHABLE } from "@/components/shared/messages";
import { useState } from "react";
import type { SetupCheck } from "@/wire/setup";
import { CopyCommand, DownloadButton } from "./setupApi";
import { sendJson } from "../shared/apiClient";

const ICONS: Record<SetupCheck["status"], { mark: string; className: string }> = {
  ok: { mark: "✓", className: "text-emerald-400 border-emerald-600/50" },
  warn: { mark: "!", className: "text-amber-300 border-amber-500/50" },
  fail: { mark: "✕", className: "text-red-400 border-red-500/50" },
  info: { mark: "i", className: "text-neutral-400 border-neutral-600" },
};

/** One line of the setup checklist: its status, the fix, and the button where the fleet can do it itself. */
export function CheckRow({
  check,
  onChanged,
  onOpenTab,
}: {
  check: SetupCheck;
  onChanged: () => void;
  onOpenTab: (tab: string) => void;
}) {
  const [busy, setBusy] = useState(false);
  const [note, setNote] = useState<string | null>(null);
  const icon = ICONS[check.status];

  async function startOllama() {
    setBusy(true);
    setNote(null);
    try {
      const res = await sendJson("/api/setup/start-ollama", "POST");
      const data = await res.json();
      setNote(data.error ?? data.message ?? null);
      onChanged();
    } catch {
      setNote(BACKEND_UNREACHABLE);
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="flex gap-3 py-2">
      <span className={`shrink-0 w-5 h-5 rounded-full border flex items-center justify-center text-[11px] font-semibold ${icon.className}`}>
        {icon.mark}
      </span>
      <div className="min-w-0 flex-1 space-y-1">
        <p className="text-sm text-neutral-100">{check.title}</p>
        <p className="text-xs text-neutral-400">{check.detail}</p>
        {check.fix && check.status !== "ok" && <p className="text-xs text-neutral-300">{check.fix}</p>}
        {check.command && check.status !== "ok" && <CopyCommand command={check.command} />}
        {check.action && (check.status !== "ok" || check.action.kind === "tab") && (
          <div className="pt-0.5">
            {check.action.kind === "pull" && check.action.url && check.action.model ? (
              <DownloadButton url={check.action.url} model={check.action.model} label={check.action.label} onDone={onChanged} />
            ) : check.action.kind === "start-ollama" ? (
              <button
                type="button"
                onClick={startOllama}
                disabled={busy}
                className="text-xs px-3 py-1 rounded-md bg-sky-600/20 text-sky-200 border border-sky-600/40 hover:bg-sky-600/30 disabled:opacity-50"
              >
                {busy ? "Starting Ollama..." : check.action.label}
              </button>
            ) : check.action.kind === "tab" && check.action.tab ? (
              <button type="button" onClick={() => onOpenTab(check.action!.tab!)} className="text-xs text-sky-400 hover:underline">
                {check.action.label} →
              </button>
            ) : null}
          </div>
        )}
        {note && <p className="text-[11px] text-neutral-400">{note}</p>}
      </div>
    </div>
  );
}
