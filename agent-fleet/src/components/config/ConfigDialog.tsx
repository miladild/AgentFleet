import { ConfigContent } from "./ConfigContent";
import { ConfigFooter } from "./ConfigFooter";
import { ConfigHeader } from "./ConfigHeader";
import type { FleetConfigState } from "./useFleetConfig";

/** The modal shell of the Config panel: a header with the tabs, the tab's content and the footer. A click outside closes it. */
export function ConfigDialog({ config }: { config: FleetConfigState }) {
  const close = () => config.setOpen(false);
  return (
    <div className="fixed inset-y-0 left-0 right-[420px] z-50 flex items-center justify-center bg-black/60 p-6" onClick={close}>
      <div className="bg-neutral-900 text-neutral-100 rounded-lg max-w-3xl w-full max-h-[88vh] flex flex-col" onClick={(e) => e.stopPropagation()}>
        <ConfigHeader
          tab={config.tab}
          setTab={config.setTab}
          machineCount={config.draft ? config.draft.nodes.length : null}
          onClose={close}
        />
        <div className="flex-1 overflow-y-auto px-6 py-4">
          <ConfigContent config={config} />
        </div>
        <ConfigFooter config={config} />
      </div>
    </div>
  );
}
