import type { ComponentProps, Dispatch, SetStateAction } from "react";
import { McpCatalogTab } from "./McpCatalogTab";
import { McpCustomTab } from "./McpCustomTab";
import { McpImportPanel } from "./McpImportPanel";
import { McpPasteTab } from "./McpPasteTab";
import { McpTabBar, type McpTab } from "./McpTabBar";
import type { useMcpCustomForm } from "./useMcpCustomForm";
import type { useMcpPaste } from "./useMcpPaste";

/** The box where a server is added: the tab strip, the open tab, and the problem with the last action. */
export function McpAddPanel({
  tab,
  onSelect,
  problem,
  setProblem,
  saving,
  onReload,
  catalog,
  custom,
  paste,
}: {
  tab: McpTab;
  onSelect: (tab: McpTab) => void;
  problem: string | null;
  setProblem: Dispatch<SetStateAction<string | null>>;
  saving: boolean;
  onReload: () => void;
  catalog: ComponentProps<typeof McpCatalogTab>;
  custom: ReturnType<typeof useMcpCustomForm>;
  paste: ReturnType<typeof useMcpPaste>;
}) {
  return (
    <div className="border border-neutral-700 rounded-md">
      <McpTabBar tab={tab} customLabel={custom.form.editing ? `Edit ${custom.form.editing}` : "Custom server"} onSelect={onSelect} />

      <div className="p-3 space-y-3">
        {tab === "catalog" && <McpCatalogTab {...catalog} />}
        {tab === "import" && <McpImportPanel onImported={onReload} />}
        {tab === "custom" && (
          <McpCustomTab
            form={custom.form}
            setForm={custom.setForm}
            saving={saving}
            testing={custom.testing}
            test={custom.test}
            setTest={custom.setTest}
            setProblem={setProblem}
            runTest={custom.runTest}
            addFromForm={custom.addFromForm}
          />
        )}
        {tab === "paste" && (
          <McpPasteTab pasted={paste.pasted} setPasted={paste.setPasted} pastedPreview={paste.pastedPreview} addPasted={paste.addPasted} saving={saving} />
        )}
        {problem && <p className="text-xs text-red-300">{problem}</p>}
      </div>
    </div>
  );
}
