import { useState } from "react";
import { getResponse } from "../shared/apiClient";
import { shareEqual } from "../shared/shareEqual";
import { usePolling } from "../shared/usePolling";
import type { PlanLink } from "./sessionModel";

/** Conversations that carried a plan get a link to its live view (the newest plan of each), refreshed every 20 seconds. */
export function useLivePlans(): Record<string, PlanLink> {
  const [livePlans, setLivePlans] = useState<Record<string, PlanLink>>({});
  usePolling((isCurrent) =>
    getResponse("/api/live/sessions", { cache: "no-store" })
      .then((res) => (res.ok ? res.json() : []))
      .then((rows: { contextId: string; planId: string; title: string; status: string }[]) => {
        if (!isCurrent()) return;
        const byContext: Record<string, PlanLink> = {};
        for (const row of rows) byContext[row.contextId] ??= { planId: row.planId, title: row.title, status: row.status };
        // An unchanged list keeps the one held, so the saved-chats list is not redrawn every 20 seconds.
        setLivePlans((current) => shareEqual(current, byContext));
      })
      .catch(() => {}),
  20_000);
  return livePlans;
}
