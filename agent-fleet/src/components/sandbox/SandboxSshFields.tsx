import { CopyCommand } from "../setup/setupApi";
import type { SandboxPayload } from "@/wire/sandbox";
import { button, input, type SandboxForm } from "./sandboxSettingsModel";

/** The SSH part of the Sandbox tab: the machine and account, the fleet's key, and how the key gets onto the machine. */
export function SandboxSshFields({
  form,
  change,
  keyInfo: key,
  busy,
  password,
  setPassword,
  onCreateKey: createKey,
  onInstallKey: installKey,
}: {
  form: SandboxForm;
  change: (patch: Partial<SandboxForm>) => void;
  keyInfo: SandboxPayload["key"] | null;
  busy: string | null;
  password: string;
  setPassword: (password: string) => void;
  onCreateKey: () => void;
  onInstallKey: () => void;
}) {
  return (
    <div className="space-y-3 border border-neutral-700 rounded-md p-3">
      <div className="flex flex-wrap gap-3">
        <label className="block">
          <span className="block text-[10px] uppercase tracking-wide text-neutral-500 mb-0.5">Machine</span>
          <input value={form.host} onChange={(e) => change({ host: e.target.value })} placeholder="192.0.2.30" className={`${input} w-44`} />
        </label>
        <label className="block">
          <span className="block text-[10px] uppercase tracking-wide text-neutral-500 mb-0.5">Port</span>
          <input value={form.port} onChange={(e) => change({ port: e.target.value })} className={`${input} w-16`} />
        </label>
        <label className="block">
          <span className="block text-[10px] uppercase tracking-wide text-neutral-500 mb-0.5">Account</span>
          <input value={form.user} onChange={(e) => change({ user: e.target.value })} placeholder="builder" className={`${input} w-32`} />
        </label>
        <label className="flex items-center gap-1.5 text-xs text-neutral-300 self-end pb-1" title="Only if the account may run sudo docker without a password">
          <input type="checkbox" checked={form.sudo} onChange={(e) => change({ sudo: e.target.checked })} />
          use sudo
        </label>
      </div>

      <div className="space-y-2">
        <label className="block">
          <span className="block text-[10px] uppercase tracking-wide text-neutral-500 mb-0.5">The fleet&apos;s key</span>
          <input value={form.keyPath} onChange={(e) => change({ keyPath: e.target.value })} className={`${input} w-full`} />
        </label>
        {key && !key.exists && (
          <div className="flex items-center gap-2">
            <button type="button" onClick={createKey} disabled={busy !== null} className={button}>
              {busy === "key" ? "Creating..." : "Create a key for the fleet"}
            </button>
            <span className="text-[11px] text-neutral-500">A new key pair only the fleet uses. The private half never leaves this computer.</span>
          </div>
        )}
        {key?.problem && <p className="text-[11px] text-amber-300">{key.problem}</p>}
        {!key && <p className="text-[11px] text-neutral-500">Looking at that path...</p>}
        {key?.publicKey && (
          <div className="space-y-2">
            <p className="text-[11px] text-neutral-400">
              The machine must trust this key once. Easiest: type that account&apos;s password here and the fleet adds the key for you
              (Linux and macOS machines; the password is used for this one sign-in and is not saved).
            </p>
            <div className="flex flex-wrap gap-2 items-center">
              <input
                type="password"
                value={password}
                onChange={(e) => setPassword(e.target.value)}
                placeholder={`password for ${form.user || "the account"}`}
                autoComplete="off"
                className={`${input} w-56`}
              />
              <button type="button" onClick={installKey} disabled={busy !== null || !password || !form.host.trim()} className={button}>
                {busy === "install" ? "Adding the key..." : "Add the key to that machine"}
              </button>
            </div>
            <details className="text-[11px] text-neutral-500">
              <summary className="cursor-pointer text-neutral-400">Or do it by hand</summary>
              <div className="mt-1 space-y-1">
                <p>On the sandbox machine, signed in as {form.user || "that account"}, run:</p>
                <CopyCommand
                  command={`mkdir -p ~/.ssh && chmod 700 ~/.ssh && echo '${key.publicKey}' >> ~/.ssh/authorized_keys && chmod 600 ~/.ssh/authorized_keys`}
                />
                <p>The public key alone:</p>
                <CopyCommand command={key.publicKey} />
              </div>
            </details>
          </div>
        )}
      </div>

      <details className="text-[11px] text-neutral-500">
        <summary className="cursor-pointer text-neutral-400">What the sandbox machine needs</summary>
        <ul className="mt-1 list-disc pl-4 space-y-0.5">
          <li>An SSH server (Ubuntu: sudo apt install openssh-server).</li>
          <li>Docker Engine: curl -fsSL https://get.docker.com | sh</li>
          <li>The account in the docker group, so it needs no password for Docker: sudo usermod -aG docker {form.user || "ACCOUNT"}, then sign out and in.</li>
          <li>Its firewall letting this computer in on port {form.port || 22}.</li>
        </ul>
      </details>
    </div>
  );
}
