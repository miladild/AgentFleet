"use client";

import { createStore, useStore } from "../shared/store";

export type ToastAction = { label: string; run: () => void };

type Toast = { id: number; text: string; action?: ToastAction };

const toasts = createStore<Toast[]>([]);
const timers = new Map<number, ReturnType<typeof setTimeout>>();
let nextId = 0;

/** Removes a message before its time is up. */
export function dismissToast(id: number) {
  clearTimeout(timers.get(id));
  timers.delete(id);
  toasts.set((current) => current.filter((toast) => toast.id !== id));
}

/**
 * Shows a short message at the bottom of the page, with an optional action such as Undo. `onExpire` runs when the
 * message goes away on its own, which is where a change that can be undone is made final.
 */
export function showToast(text: string, { action, duration = 5000, onExpire }: { action?: ToastAction; duration?: number; onExpire?: () => void } = {}): number {
  const id = ++nextId;
  toasts.set((current) => [...current, { id, text, action }]);
  timers.set(
    id,
    setTimeout(() => {
      dismissToast(id);
      onExpire?.();
    }, duration),
  );
  return id;
}

/** Where the messages appear. Mounted once, by the page. */
export function ToastHost() {
  const items = useStore(toasts);
  return (
    <div className="ui-toasts" role="status">
      {items.map(({ id, text, action }) => (
        <div key={id} className="ui-toast">
          <span>{text}</span>
          {action && (
            <button
              type="button"
              onClick={() => {
                dismissToast(id);
                action.run();
              }}
            >
              {action.label}
            </button>
          )}
        </div>
      ))}
    </div>
  );
}
