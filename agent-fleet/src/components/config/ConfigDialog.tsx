import { usePanel } from "../panels/panelStore";
import { Sheet, SheetBody } from "../ui/Sheet";
import { ConfigContent } from "./ConfigContent";
import { ConfigFooter } from "./ConfigFooter";
import { ConfigHeader } from "./ConfigHeader";
import { ConfigTabs } from "./ConfigTabs";
import type { FleetConfigState } from "./useFleetConfig";

/** The side sheet of the Config panel: a header, the section list beside the section's content, and the footer. */
export function ConfigDialog({ config }: { config: FleetConfigState }) {
  const { zIndex } = usePanel("config");
  const close = () => config.setOpen(false);
  return (
    <Sheet open={config.open} onClose={close} zIndex={zIndex} label="Fleet configuration" className="cfg-sheet">
      <ConfigHeader onClose={close} />
      <div className="cfg">
        <ConfigTabs tab={config.tab} setTab={config.setTab} machineCount={config.draft ? config.draft.nodes.length : null} />
        <SheetBody className="cfg-panel">
          <ConfigContent config={config} />
        </SheetBody>
      </div>
      <ConfigFooter config={config} />
    </Sheet>
  );
}
