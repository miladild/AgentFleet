import { useEffect, useState } from "react";

export type FleetMode = "conservative" | "aggressive";

export function FleetModeToggle() {
  const [mode, setMode] = useState<FleetMode | null>(null);
  const [pending, setPending] = useState(false);

  useEffect(() => {
    fetch("/api/fleet-mode")
      .then((res) => res.json())
      .then((data) => setMode(data.mode))
      .catch(() => setMode(null));
  }, []);

  async function toggle() {
    if (!mode || pending) return;
    const next: FleetMode = mode === "conservative" ? "aggressive" : "conservative";
    setPending(true);
    try {
      const res = await fetch("/api/fleet-mode", {
        method: "POST",
        headers: { "content-type": "application/json" },
        body: JSON.stringify({ mode: next }),
      });
      const data = await res.json();
      setMode(data.mode);
    } finally {
      setPending(false);
    }
  }

  const isAggressive = mode === "aggressive";

  return (
    <button
      type="button"
      onClick={toggle}
      disabled={mode === null || pending}
      title="Aggressive mode routes ordinary chat and unpinned plan steps to the hub"
      className={`absolute top-4 right-4 rounded-full px-4 py-2 text-sm font-medium transition-colors disabled:opacity-50 ${
        isAggressive
          ? "bg-amber-500/20 text-amber-300 border border-amber-500/40"
          : "bg-neutral-800 text-neutral-300 border border-neutral-700"
      }`}
    >
      {mode === null
        ? "Loading..."
        : isAggressive
          ? "Hub mode: Aggressive (night)"
          : "Hub mode: Conservative (day)"}
    </button>
  );
}

export function PlanModeToggle() {
  const [enabled, setEnabled] = useState<boolean | null>(null);
  const [pending, setPending] = useState(false);

  useEffect(() => {
    fetch("/api/plan-mode")
      .then((res) => res.json())
      .then((data) => setEnabled(data.enabled))
      .catch(() => setEnabled(null));
  }, []);

  async function toggle() {
    if (enabled === null || pending) return;
    setPending(true);
    try {
      const res = await fetch("/api/plan-mode", {
        method: "POST",
        headers: { "content-type": "application/json" },
        body: JSON.stringify({ enabled: !enabled }),
      });
      const data = await res.json();
      setEnabled(data.enabled);
    } finally {
      setPending(false);
    }
  }

  return (
    <button
      type="button"
      onClick={toggle}
      disabled={enabled === null || pending}
      title="When on, the agent proposes a plan and waits for you to reply CONFIRM before writing files or running code"
      className={`absolute top-16 right-4 rounded-full px-4 py-2 text-sm font-medium transition-colors disabled:opacity-50 ${
        enabled
          ? "bg-sky-500/20 text-sky-300 border border-sky-500/40"
          : "bg-neutral-800 text-neutral-300 border border-neutral-700"
      }`}
    >
      {enabled === null ? "Loading..." : enabled ? "Plan mode: On" : "Plan mode: Off"}
    </button>
  );
}
