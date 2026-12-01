"use client";

import { useCallback, useEffect, useState } from "react";
import { getResponse, sendJson } from "../shared/apiClient";
import { announceFleetChanged } from "../setup/setupApi";
import { SandboxSshFields } from "./SandboxSshFields";
import { SandboxTestResult } from "./SandboxTestResult";
import { MODES, button, input, toConfig, toForm, type Form, type SandboxPayload, type TestResult } from "./sandboxSettingsModel";

/** The Sandbox tab: where run_sandboxed_code runs, with help for the SSH key and a real test. Applies on Save. */
export function SandboxSettings() {
  const [payload, setPayload] = useState<SandboxPayload | null>(null);
  const [form, setForm] = useState<Form | null>(null);
  const [test, setTest] = useState<TestResult | null>(null);
  const [busy, setBusy] = useState<string | null>(null);
  const [message, setMessage] = useState<{ text: string; error: boolean } | null>(null);
  const [password, setPassword] = useState("");

  const load = useCallback(async (resetForm: boolean, keyPath?: string) => {
    try {
      const query = keyPath ? `?keyPath=${encodeURIComponent(keyPath)}` : "";
      const res = await getResponse(`/api/setup/sandbox${query}`, { cache: "no-store" });
      const data: SandboxPayload = await res.json();
      setPayload(data);
      if (resetForm) setForm(toForm(data));
    } catch {
      setMessage({ text: "Could not reach the backend.", error: true });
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

  if (!payload || !form) return <p className="text-sm text-neutral-500">{message?.text ?? "Loading..."}</p>;

  const saved = payload.saved;
  const sameMachine = (form.host.trim() || null) === (saved.host ?? null) && (Number(form.port) || 22) === (saved.port ?? 22);
  // The identity to remember: what the last test saw, or what is already remembered for this same machine.
  const hostKey = test?.hostKey ?? (sameMachine ? saved.hostKey : null);
  const ssh = form.mode === "ssh";
  const dirty = JSON.stringify(toConfig(form, hostKey)) !== JSON.stringify(toConfig(toForm(payload), saved.hostKey));

  function change(patch: Partial<Form>) {
    setForm({ ...form!, ...patch });
    if (patch.host !== undefined || patch.port !== undefined || patch.mode !== undefined || patch.user !== undefined) setTest(null);
    setMessage(null);
  }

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
      setMessage({ text: "Could not reach the backend.", error: true });
      return null;
    } finally {
      setBusy(null);
    }
  }

  async function runTest() {
    const result: TestResult | null = await call("test", "/api/setup/sandbox/test", "POST", toConfig(form!, hostKey));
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
    const result = await call("install", "/api/setup/sandbox/install-key", "POST", {
      host: form!.host,
      port: Number(form!.port) || 22,
      user: form!.user,
      password,
      keyPath: form!.keyPath,
      hostKey: sameMachine ? saved.hostKey : null,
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

  const key = payload.key.path === form.keyPath.trim() ? payload.key : null;
  const prep = payload.prepare;

  return (
    <div className="space-y-4">
      <div className="text-xs text-neutral-400 space-y-1">
        <p>
          <code>run_sandboxed_code</code> lets the model run a Python, JavaScript or shell snippet and see its output. Each run gets a
          fresh Docker container with no access to your files, no root, 512 MB of memory and a time limit. It can reach the internet, so
          it can install packages.
        </p>
        <p className="text-neutral-500">In use now: {payload.active.summary}.</p>
      </div>

      <div className="grid grid-cols-1 sm:grid-cols-2 gap-2">
        {MODES.map((mode) => (
          <label
            key={mode.value}
            className={`flex gap-2 items-start rounded-md border p-2 cursor-pointer ${
              form.mode === mode.value ? "border-sky-500/60 bg-sky-500/10" : "border-neutral-700 hover:border-neutral-600"
            }`}
          >
            <input type="radio" className="mt-0.5" checked={form.mode === mode.value} onChange={() => change({ mode: mode.value })} />
            <span>
              <span className="block text-xs text-neutral-100">{mode.label}</span>
              <span className="block text-[11px] text-neutral-500">{mode.hint}</span>
            </span>
          </label>
        ))}
      </div>

      {(form.mode === "local" || form.mode === "auto") && !payload.dockerOnThisMachine && (
        <p className="text-xs text-amber-200 bg-amber-500/10 border border-amber-500/30 rounded p-2">
          Docker is not installed on this computer, so {form.mode === "auto" ? "Automatic means off" : "this will not work yet"}. Install
          Docker Desktop from docker.com (Windows, macOS) or Docker Engine (Linux), start it, then press Test. Or use another machine over SSH.
        </p>
      )}

      {ssh && (
        <SandboxSshFields
          form={form}
          change={change}
          keyInfo={key}
          busy={busy}
          password={password}
          setPassword={setPassword}
          onCreateKey={createKey}
          onInstallKey={installKey}
        />
      )}

      {form.mode !== "off" && (
        <label className="flex items-center gap-2 text-xs text-neutral-400">
          Time limit per run
          <input value={form.timeoutSeconds} onChange={(e) => change({ timeoutSeconds: e.target.value })} className={`${input} w-14`} />
          seconds (1 to 120)
        </label>
      )}

      <div className="flex flex-wrap items-center gap-2">
        {form.mode !== "off" && (
          <button type="button" onClick={runTest} disabled={busy !== null || (ssh && !form.host.trim())} className={button}>
            {busy === "test" ? "Testing..." : "Test"}
          </button>
        )}
        <button
          type="button"
          onClick={save}
          disabled={busy !== null || !dirty}
          className="text-xs px-3 py-1.5 rounded-md bg-emerald-600/20 text-emerald-300 border border-emerald-600/40 hover:bg-emerald-600/30 disabled:opacity-40"
        >
          {busy === "save" ? "Saving..." : dirty ? "Save" : "Saved"}
        </button>
        {message && <span className={`text-xs ${message.error ? "text-red-300" : "text-neutral-400"}`}>{message.text}</span>}
      </div>

      {test && (
        <SandboxTestResult test={test} saved={saved} sameMachine={sameMachine} prep={prep} busy={busy} onPrepare={prepare} />
      )}

      {prep && (
        <p className={`text-xs ${prep.state === "failed" ? "text-red-300" : prep.state === "done" ? "text-emerald-300" : "text-neutral-400"}`}>
          {prep.state === "running"
            ? `Preparing the sandbox: ${prep.step}...`
            : prep.state === "done"
              ? `Sandbox ready. A test run printed: ${prep.output}`
              : `Preparing the sandbox failed while ${prep.step}: ${prep.error}`}
        </p>
      )}
    </div>
  );
}
