"use client";

import { createStore, useStore } from "../shared/store";
import type { Shown } from "./useApprovalList";

// The waiting requests as the approval cards last read them, for other parts that list them. Only the cards poll.
const store = createStore<Shown[]>([]);

export function publishApprovals(items: Shown[]) {
  store.set(items);
}

export function useWaitingApprovals(): Shown[] {
  return useStore(store);
}
