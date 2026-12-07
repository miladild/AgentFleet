"use client";

import { BACKEND_UNREACHABLE, type Notice } from "@/components/shared/messages";
import { useCallback, useEffect, useState } from "react";
import { getResponse } from "../shared/apiClient";
import type { SandboxPayload } from "@/wire/sandbox";
import { toForm, type SandboxForm } from "./sandboxSettingsModel";

/** The sandbox tab's status line; the same shape as the shared notice. */
export type SandboxMessage = Notice;

/** The sandbox settings as the backend reports them, and the form they fill; follows a running image download and a typed key path. */
export function useSandboxData() {
  const [payload, setPayload] = useState<SandboxPayload | null>(null);
  const [form, setForm] = useState<SandboxForm | null>(null);
  const [message, setMessage] = useState<SandboxMessage | null>(null);

  const load = useCallback(async (resetForm: boolean, keyPath?: string) => {
    try {
      const query = keyPath ? `?keyPath=${encodeURIComponent(keyPath)}` : "";
      const res = await getResponse(`/api/setup/sandbox${query}`, { cache: "no-store" });
      const data: SandboxPayload = await res.json();
      setPayload(data);
      if (resetForm) setForm(toForm(data));
    } catch {
      setMessage({ text: BACKEND_UNREACHABLE, error: true });
    }
  }, []);

  useEffect(() => {
    void load(true);
  }, [load]);

  // Follow the image download while it runs.
  useEffect(() => {
    if (payload?.prepare?.state !== "running") return;
    const timer = setTimeout(() => void load(false, form?.keyPath.trim()), 2000);
    return () => clearTimeout(timer);
  }, [payload, load, form?.keyPath]);

  // Describe the key at the path being typed (does it exist, what is its public half).
  const typedKeyPath = form?.keyPath.trim();
  useEffect(() => {
    if (!typedKeyPath || payload?.key.path === typedKeyPath) return;
    const timer = setTimeout(() => void load(false, typedKeyPath), 400);
    return () => clearTimeout(timer);
  }, [typedKeyPath, payload?.key.path, load]);

  return { payload, setPayload, form, setForm, message, setMessage, load };
}
