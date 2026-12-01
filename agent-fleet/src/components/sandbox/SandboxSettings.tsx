"use client";

import { SandboxSshFields } from "./SandboxSshFields";
import { SandboxTestResult } from "./SandboxTestResult";
import { isSameMachine, toConfig, toForm } from "./sandboxSettingsModel";
import {
  DockerMissingNote,
  SandboxButtons,
  SandboxIntro,
  SandboxModes,
  SandboxPrepareNote,
  SandboxTimeLimit,
} from "./SandboxSections";
import { useSandboxActions } from "./useSandboxActions";
import { useSandboxData } from "./useSandboxData";

/** The Sandbox tab: where run_sandboxed_code runs, with help for the SSH key and a real test. Applies on Save. */
export function SandboxSettings() {
  const data = useSandboxData();
  const { payload, form, message } = data;
  const actions = useSandboxActions(data);
  const { test, busy, password, setPassword, hostKey, change, runTest, save, createKey, installKey, prepare } = actions;

  if (!payload || !form) return <p className="text-sm text-neutral-500">{message?.text ?? "Loading..."}</p>;

  const saved = payload.saved;
  const sameMachine = isSameMachine(form, saved);
  const ssh = form.mode === "ssh";
  const dirty = JSON.stringify(toConfig(form, hostKey)) !== JSON.stringify(toConfig(toForm(payload), saved.hostKey));
  const key = payload.key.path === form.keyPath.trim() ? payload.key : null;
  const prep = payload.prepare;

  return (
    <div className="space-y-4">
      <SandboxIntro summary={payload.active.summary} />

      <SandboxModes mode={form.mode} onChange={(mode) => change({ mode })} />

      {(form.mode === "local" || form.mode === "auto") && !payload.dockerOnThisMachine && <DockerMissingNote mode={form.mode} />}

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

      {form.mode !== "off" && <SandboxTimeLimit value={form.timeoutSeconds} onChange={(timeoutSeconds) => change({ timeoutSeconds })} />}

      <SandboxButtons
        mode={form.mode}
        busy={busy}
        dirty={dirty}
        needsHost={ssh && !form.host.trim()}
        message={message}
        onTest={runTest}
        onSave={save}
      />

      {test && <SandboxTestResult test={test} saved={saved} sameMachine={sameMachine} prep={prep} busy={busy} onPrepare={prepare} />}

      {prep && <SandboxPrepareNote prep={prep} />}
    </div>
  );
}
