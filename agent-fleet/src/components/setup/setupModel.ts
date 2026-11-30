import type { SetupCheck, SetupReport } from "./setupApi";

export type NodeLite = { name: string; url: string; model: string; vision: boolean; fallback: boolean };

export const AREAS: { key: SetupCheck["area"]; title: string }[] = [
  { key: "machines", title: "Machines and models" },
  { key: "sandbox", title: "Code sandbox" },
  { key: "tools", title: "Tools" },
  { key: "network", title: "Network and security" },
];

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

export const tagged = (model: string) => (model.includes(":") ? model : `${model}:latest`);
