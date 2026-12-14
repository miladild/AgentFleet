import { usePanel } from "../panels/panelStore";
import { Sheet, SheetBody } from "../ui/Sheet";
import { ConfigContent } from "./ConfigContent";
import { ConfigFooter } from "./ConfigFooter";
import { ConfigHeader } from "./ConfigHeader";
import type { FleetConfigState } from "./useFleetConfig";

/** The side sheet of the Config panel: a header with the tabs, the tab's content and the footer. */
export function ConfigDialog({ config }: { config: FleetConfigState }) {
  const { zIndex } = usePanel("config");
  const close = () => config.setOpen(false);
  return (
    <Sheet open={config.open} onClose={close} zIndex={zIndex} label="Fleet configuration">
      <ConfigHeader
        tab={config.tab}
        setTab={config.setTab}
        machineCount={config.draft ? config.draft.nodes.length : null}
        onClose={close}
      />
      <SheetBody>
        <ConfigContent config={config} />
      </SheetBody>
      <ConfigFooter config={config} />
    </Sheet>
  );
}
