import type { SetupCheck, SetupReport } from "@/wire/setup";

/** The fields the setup page needs from one model machine: its name, address, model, and whether it does vision and is the fallback. */
export type NodeLite ={ name: string; url: string; model: string; vision: boolean; fallback: boolean };

/** The setup report areas in display order, each with the heading its section shows. */
export const AREAS:{ key: SetupCheck["area"]; title: string }[] = [
  { key: "machines", title: "Machines and models" },
  { key: "sandbox", title: "Code sandbox" },
  { key: "tools", title: "Tools" },
  { key: "network", title: "Network and security" },
];

/** Whether an address points at this computer or the hub: loopback, or the hub's own hostname or addresses. */
export function isLocalAddress(url: string, report: SetupReport): boolean {
  try {
    const host = new URL(url).hostname.toLowerCase().replace(/^\[|\]$/g, "");
    return (
      host === "localhost" ||
      host === "127.0.0.1" ||
      host === "::1" ||
      host === report.hub.hostname.toLowerCase() ||
      report.hub.addresses.includes(host)
    );
  } catch {
    return false;
  }
}

/** Adds ":latest" to a model name that has no tag, so names compare the way Ollama lists them. */
export const tagged =(model: string) => (model.includes(":") ? model : `${model}:latest`);
