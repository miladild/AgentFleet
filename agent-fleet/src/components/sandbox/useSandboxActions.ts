"use client";

import { BACKEND_UNREACHABLE } from "@/components/shared/messages";
import { useState } from "react";
import { sendJson } from "../shared/apiClient";
import { announceFleetChanged } from "../setup/setupApi";
import type { SandboxPayload, SandboxTestResult } from "@/wire/sandbox";
import { isSameMachine, rememberedHostKey, toConfig, toForm, type SandboxForm } from "./sandboxSettingsModel";
import type { SandboxMessage } from "./useSandboxData";

type ActionInputs = {
  payload: SandboxPayload | null;
  form: SandboxForm | null;
  setPayload: (payload: SandboxPayload) => void;
  setForm: (form: SandboxForm) => void;
  setMessage: (message: SandboxMessage | null) => void;
  load: (resetForm: boolean, keyPath?: string) => Promise<void>;
};

/** One request to the sandbox API: which action is busy, and the message when it fails. Resolves to the answer, or null. */
function useSandboxRequest(setMessage: ActionInputs["setMessage"]) {
  const [busy, setBusy] = useState<string | null>(null);

  async function call(label: string, url: string, method: "POST" | "PUT", body: unknown) {
    setBusy(label);
    setMessage(null);
    try {
      const res = await sendJson(url, method, body);
      const data = await res.json().catch(() => ({}));
      if (!res.ok) {
        setMessage({ text: data.error ?? `HTTP ${res.status}`, error: true });
        return null;
      }
      return data;
    } catch {
      setMessage({ text: BACKEND_UNREACHABLE, error: true });
      return null;
    } finally {
      setBusy(null);
    }
  }

  return { busy, call };
}

/** The sandbox's buttons: change a field, test, save, create or install a key, and prepare the image. */
export function useSandboxActions({ payload, form, setPayload, setForm, setMessage, load }: ActionInputs) {
  const [test, setTest] = useState<SandboxTestResult | null>(null);
  const [password, setPassword] = useState("");
  const { busy, call } = useSandboxRequest(setMessage);
  const hostKey = payload && form ? rememberedHostKey(test, form, payload.saved) : null;

  function change(patch: Partial<SandboxForm>) {
    setForm({ ...form!, ...patch });
    if (patch.host !== undefined || patch.port !== undefined || patch.mode !== undefined || patch.user !== undefined) setTest(null);
    setMessage(null);
  }

  async function runTest() {
    const result: SandboxTestResult | null = await call("test", "/api/setup/sandbox/test", "POST", toConfig(form!, hostKey));
    if (result) setTest(result);
  }

  async function save() {
    const data: SandboxPayload | null = await call("save", "/api/setup/sandbox", "PUT", toConfig(form!, hostKey));
    if (data) {
      setPayload(data);
      setForm(toForm(data));
      setMessage({ text: data.message ?? "Saved.", error: false });
      announceFleetChanged();
    }
  }

  async function createKey() {
    const key = await call("key", "/api/setup/sandbox/key", "POST", { path: form!.keyPath });
    if (key) await load(false, form!.keyPath.trim());
  }

  async function installKey() {
    const sameMachine = isSameMachine(form!, payload!.saved);
    const result = await call("install", "/api/setup/sandbox/install-key", "POST", {
      host: form!.host,
      port: Number(form!.port) || 22,
      user: form!.user,
      password,
      keyPath: form!.keyPath,
      hostKey: sameMachine ? payload!.saved.hostKey : null,
    });
    setPassword("");
    if (result) {
      if (result.ok) await runTest();
      setMessage({ text: result.message, error: !result.ok });
    }
  }

  async function prepare() {
    const status = await call("prepare", "/api/setup/sandbox/prepare", "POST", toConfig(form!, hostKey));
    if (status) await load(false, form!.keyPath.trim());
  }

  return { test, busy, password, setPassword, hostKey, change, runTest, save, createKey, installKey, prepare };
}
