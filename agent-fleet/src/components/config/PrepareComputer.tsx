import { useEffect,useState } from "react";
import type { HubInfo } from "@/wire/setup";
import { CopyCommand } from "../setup/setupApi";
import { getResponse } from "../shared/apiClient";

/** How to get another computer ready: the worker scripts with this hub's address filled in, or the same by hand. */
export function PrepareComputer() {
  const [open, setOpen] = useState(false);
  const [hub, setHub] = useState<HubInfo | null>(null);

  useEffect(() => {
    if (open && !hub) {
      getResponse("/api/setup/hub")
        .then((res) => res.json())
        .then(setHub)
        .catch(() => {});
    }
  }, [open, hub]);

  const address = hub?.addresses[0] ?? "THIS-COMPUTERS-IP";
  return (
    <details className="text-[11px] text-neutral-400" open={open} onToggle={(e) => setOpen((e.target as HTMLDetailsElement).open)}>
      <summary className="cursor-pointer text-sky-400">How do I get another computer ready?</summary>
      <div className="mt-2 space-y-2">
        <p>
          The other computer needs Ollama, listening on the network, with its firewall letting only this computer in. Copy Agent Fleet to it
          (the same download, or a clone; only the scripts folder is used), then run the line for its system in that folder.
          {hub && hub.addresses.length > 1 && ` This computer has several addresses (${hub.addresses.join(", ")}); use the one on the same network as that computer.`}
        </p>
        <p className="text-neutral-300">Windows, in PowerShell as administrator:</p>
        <CopyCommand command={`.\\scripts\\Setup-Worker.ps1 -AllowFrom ${address} -KeepAwake`} />
        <p className="text-neutral-300">Linux:</p>
        <CopyCommand command={`sudo bash scripts/setup-worker.sh --allow-from ${address}`} />
        <details>
          <summary className="cursor-pointer text-neutral-400">Without Agent Fleet on that computer (Windows, by hand)</summary>
          <div className="mt-1 space-y-1">
            <p>Install Ollama from ollama.com, then in PowerShell as administrator:</p>
            <CopyCommand
              command={`[Environment]::SetEnvironmentVariable('OLLAMA_HOST', '0.0.0.0', 'Machine')\nNew-NetFirewallRule -DisplayName 'Ollama from the Agent Fleet hub' -Direction Inbound -Protocol TCP -LocalPort 11434 -RemoteAddress ${address} -Action Allow`}
            />
            <p>
              Then quit Ollama from the notification area and start it again. Ollama&apos;s installer may also have added its own rule that lets every
              computer in; the script narrows that one too.
            </p>
          </div>
        </details>
        <p>
          Then type that computer&apos;s address above and press Connect. Models can be downloaded onto it from here: nothing else needs doing
          on it. Ollama has no password, so never forward its port on your router.
        </p>
      </div>
    </details>
  );
}
