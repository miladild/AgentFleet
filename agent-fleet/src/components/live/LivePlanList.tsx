"use client";

import { useEffect, useState } from "react";
import { BACKEND_UNREACHABLE } from "@/components/shared/messages";
import { formatDateTime, statusWords } from "@/components/shared/textFormat";
import { LiveThemeSwitch } from "./LiveThemeSwitch";
import { getJson } from "../shared/apiClient";
import type { PlanSummary } from "@/wire/plan";

const STATUS_COLOR: Record<string, string> = {
  running: "var(--cyan)",
  approved: "var(--yellow)",
  "awaiting-approval": "var(--yellow)",
  blocked: "var(--red)",
  done: "var(--green)",
  rejected: "var(--muted)",
};

export function PlanList() {
  const [plans, setPlans] = useState<PlanSummary[] | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    getJson<PlanSummary[]>("/api/plans")
      .then((res) => (res.ok ? res.data : Promise.reject(new Error())))
      .then((data: PlanSummary[]) => setPlans(data))
      .catch(() => setError(BACKEND_UNREACHABLE));
  }, []);

  return (
    <div className="live-root" style={{ gridTemplateRows: "auto minmax(0, 1fr)" }}>
      <div className="live-bar">
        <a className="mod logo" href="/">◢ FLEET</a>
        <span className="mod title">
          <span>plans</span>
        </span>
        <a className="mod" href="/live" title="Follow what the fleet is doing now">◎ follow</a>
        <LiveThemeSwitch />
      </div>
      <div style={{ padding: 16, overflow: "auto" }}>
        {error && (
          <div className="live-empty">
            <span style={{ color: "var(--red)" }}>{error}</span>
          </div>
        )}
        {!error && plans === null && (
          <div className="live-empty">
            <span className="live-glow-text">loading the plans…</span>
          </div>
        )}
        {plans?.length === 0 && <div className="live-empty">no plans yet</div>}
        {plans && plans.length > 0 && (
          <section className="live-tile focus" style={{ maxWidth: 820, margin: "0 auto" }}>
            <header>
              <b>ls</b> ~/plans
            </header>
            <div style={{ padding: 8 }}>
              {plans.map((plan) => (
                <a
                  key={plan.id}
                  href={`/live/${plan.id}`}
                  className="live-machine"
                  style={{ display: "flex", gap: 12, marginBottom: 6, textDecoration: "none", ["--m" as string]: STATUS_COLOR[plan.status] }}
                >
                  <span style={{ color: STATUS_COLOR[plan.status] ?? "var(--fg)", width: 150 }}>{statusWords(plan.status)}</span>
                  <span style={{ flex: 1, color: "var(--fg)", overflow: "hidden", textOverflow: "ellipsis", whiteSpace: "nowrap" }}>{plan.title}</span>
                  <span style={{ color: "var(--muted)" }}>
                    {plan.stepsDone}/{plan.stepsTotal} · {formatDateTime(plan.updatedUtc)}
                  </span>
                </a>
              ))}
            </div>
          </section>
        )}
      </div>
    </div>
  );
}
