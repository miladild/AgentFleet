"use client";

import { useCallback, useEffect, useState } from "react";
import type { SetupReport } from "@/wire/setup";
import { openConfig } from "./setupApi";
import { getJson } from "../shared/apiClient";
import { usePolling } from "../shared/usePolling";
import { Button, Icon, cx } from "../ui";

/**
 * Shown above the chat list when the fleet is not ready to answer yet, or on its very first run: says what is
 * missing in a line and opens the Setup tab, where each item has its fix.
 */
export function SetupBanner({ className }: { className?: string }) {
  const [report, setReport] = useState<SetupReport | null>(null);
  const [offline, setOffline] = useState(false);

  const load = useCallback(async () => {
    try {
      const res = await getJson<SetupReport>("/api/setup");
      if (!res.ok) throw new Error();
      setReport(res.data);
      setOffline(false);
    } catch {
      setOffline(true);
    }
  }, []);

  useEffect(() => {
    void load();
    const again = () => void load();
    window.addEventListener("fleet:changed", again);
    return () => window.removeEventListener("fleet:changed", again);
  }, [load]);

  // While the backend is still starting (or stopped), look again every few seconds.
  usePolling(() => void load(), 4000, { enabled: offline, immediate: false });

  if (offline) {
    return (
      <div className={cx("setup-banner", className)}>
        <Icon name="alert" size={16} className="setup-banner-icon" />
        <p className="setup-banner-text">
          The fleet&apos;s backend is not answering yet. If you just started it, give it a few seconds. If this stays, its log is in the
          backend folder (logs), and scripts/Test-Fleet.ps1 says what is wrong.
        </p>
      </div>
    );
  }

  if (!report) return null;
  const failing = report.checks.filter((check) => check.status === "fail");
  if (failing.length === 0 && !(report.firstRun && !report.ready)) return null;

  return (
    <div className={cx("setup-banner", className)}>
      <Icon name="alert" size={16} className="setup-banner-icon" />
      <div className="setup-banner-body">
        <p className="setup-banner-title">
          {report.ready ? "Almost there" : report.firstRun ? "Welcome! A few steps before the first chat" : "The fleet cannot answer yet"}
        </p>
        <ul className="setup-banner-list">
          {failing.slice(0, 3).map((check) => (
            <li key={check.id}>{check.title}</li>
          ))}
          {failing.length > 3 && <li>and {failing.length - 3} more</li>}
        </ul>
        <div>
          <Button size="sm" onClick={() => openConfig("setup")}>
            Open setup
          </Button>
        </div>
      </div>
    </div>
  );
}
