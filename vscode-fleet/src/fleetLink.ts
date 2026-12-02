/**
 * How a VS Code chat joins a fleet conversation. Kept free of the vscode module so it can be tested with plain Node
 * (see test/fleetLink.test.js). The topics live in pickerRouting.ts, chatText.ts and webUi.ts; this file re-exports
 * them so existing imports keep working.
 */
export * from "./pickerRouting";
export * from "./chatText";
export * from "./webUi";

/** One AG-UI context entry: what it is, and its value. */
interface ContextEntry {
  description: string;
  value: string;
}

const MAX_CONTEXT_VALUE_CHARS = 2000;
const UNSAFE_PATH_CHARACTER = /[\u0000-\u001f\u007f-\u009f20282029]/;

/**
 * Whether an address points at this computer: localhost, 127.0.0.1 or ::1, with or without brackets around the IPv6
 * form. An address that does not parse is not loopback.
 */
export function isLoopbackUrl(url: string): boolean {
  try {
    const host = new URL(url).hostname.replace(/^\[|\]$/g, "").toLowerCase();
    return host === "localhost" || host === "127.0.0.1" || host === "::1";
  } catch {
    return false;
  }
}

/**
 * The folder paths that go into the context: local file folders only, each kept whole, within the size limit.
 */
function localFolderPaths(folders: ReadonlyArray<{ scheme: string; fsPath: string }>): string[] {
  const local: string[] = [];
  let used = 0;
  for (const folder of folders) {
    const path = folder.fsPath;
    if (folder.scheme !== "file" || !path || UNSAFE_PATH_CHARACTER.test(path) || local.includes(path)) {
      continue;
    }

    // Keep paths whole. A partial path looks valid but sends the agent to the wrong place.
    const added = path.length + (local.length === 0 ? 0 : 2);
    if (used + added > MAX_CONTEXT_VALUE_CHARS) {
      continue;
    }

    local.push(path);
    used += added;
  }
  return local;
}

/**
 * The workspace folders as AG-UI context, so the fleet knows which project "the tests" or "this file" means. Only when
 * the backend runs on this same computer: the fleet's file tools work on the hub's disk, and a path on another
 * machine (or a remote workspace) would send it looking in the wrong place.
 */
export function workspaceContext(backendUrl: string, folders: ReadonlyArray<{ scheme: string; fsPath: string }>): ContextEntry[] {
  if (!isLoopbackUrl(backendUrl)) {
    return [];
  }

  const local = localFolderPaths(folders);

  if (local.length === 0) {
    return [];
  }

  return [
    {
      description: local.length === 1 ? "The project folder the user is working in (open in VS Code)" : "The project folders open in VS Code",
      value: local.join("; "),
    },
  ];
}
