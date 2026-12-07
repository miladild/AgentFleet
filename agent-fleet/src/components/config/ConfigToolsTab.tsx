import { ApprovalSettings } from "../approvals/ApprovalSettings";
import { DEFAULT_APPROVAL_CONFIG } from "../approvals/approvalPresentation";
import { ToolsSettings } from "../tools/ToolsSettings";
import type { FleetConfigData } from "@/wire/config";
import type { FleetConfigState } from "./useFleetConfig";

/** The chat approvals and the tools (built-in, MCP servers and custom commands). */
export function ConfigToolsTab({ config, draft }: { config: FleetConfigState; draft: FleetConfigData }) {
  const { saving, save, setDraft, setMessage } = config;
  return (
    <div className="space-y-6">
      <ApprovalSettings
        settings={draft.chatApprovals ?? DEFAULT_APPROVAL_CONFIG}
        onSaved={(chatApprovals, version, text) => {
          // The saved snapshot is left as it is (machines and routing model only): taking a new one would mark
          // machine edits that are still unsaved as saved.
          setDraft({ ...draft, chatApprovals, version: version || draft.version });
          setMessage({ text, error: false });
        }}
      />
      <ToolsSettings
        servers={draft.mcpServers ?? {}}
        statuses={draft.mcpStatus ?? []}
        tools={draft.tools}
        customTools={draft.customTools ?? {}}
        customStatus={draft.customStatus ?? []}
        saving={saving}
        onSave={(mcpServers, tools) => save({ ...draft, mcpServers, tools })}
        onSaveCustom={(customTools) => save({ ...draft, customTools })}
        onReload={() => setDraft(null)}
      />
    </div>
  );
}
