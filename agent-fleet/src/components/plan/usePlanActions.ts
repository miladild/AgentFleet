"use client";

import { BACKEND_UNREACHABLE } from "@/components/shared/messages";
import { useState } from "react";
import { sendJson } from "../shared/apiClient";
import { refusalMessage } from "./planActionError";
import type { Plan } from "@/wire/plan";

/** The approve, stop and reject requests for one plan, with the busy flag and the error of the last one. */
export function usePlanActions(planId: string, refresh: () => Promise<unknown>) {
  const [busy, setBusy] = useState(false);
  const [actionError, setActionError] = useState<string | null>(null);

  async function approve(body: object, onApproved: (approved: Plan | null) => void) {
    setBusy(true);
    setActionError(null);
    try {
      const res = await sendJson(`/api/plans/${planId}/approve`, "POST", body);
      if (!res.ok) {
        const data = await res.json().catch(() => ({}));
        setActionError(refusalMessage(data, "Could not approve the plan."));
        return;
      }
      const approved = (await res.json().catch(() => null)) as Plan | null;
      await refresh();
      onApproved(approved);
    } catch {
      setActionError(BACKEND_UNREACHABLE);
    } finally {
      setBusy(false);
    }
  }

  async function post(action: "stop" | "reject", failure: string) {
    setBusy(true);
    setActionError(null);
    try {
      const res = await sendJson(`/api/plans/${planId}/${action}`, "POST");
      if (!res.ok) {
        const data = await res.json().catch(() => ({}));
        setActionError(refusalMessage(data, failure));
      }
      await refresh();
    } finally {
      setBusy(false);
    }
  }

  return {
    busy,
    actionError,
    approve,
    stop: () => post("stop", "Could not stop the plan."),
    reject: () => post("reject", "Could not reject the plan."),
  };
}
