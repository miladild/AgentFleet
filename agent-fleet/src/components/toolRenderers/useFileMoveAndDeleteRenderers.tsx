import { useRenderTool } from "@copilotkit/react-core/v2";
import { z } from "zod";
import { ToolFrame } from "./ToolFrame";

/** Registers the chat cards for move_file and delete_file. A failure shows the error text instead of the success label. */
export function useFileMoveAndDeleteRenderers() {
  useRenderTool(
    {
      name: "move_file",
      parameters: z.object({ source: z.string(), destination: z.string(), overwrite: z.boolean().optional() }),
      render: ({ parameters, status, result }) => {
        const detail = `${parameters?.source ?? ""} → ${parameters?.destination ?? ""}`;
        if (status !== "complete") return <ToolFrame label="Moving" detail={detail} />;
        const text = typeof result === "string" ? result : JSON.stringify(result);
        const failed = text.startsWith("Error:");
        return (
          <ToolFrame label={failed ? "Could not move" : "Moved"} detail={detail}>
            {failed && <div className="px-3 py-1.5 text-xs text-red-400">{text}</div>}
          </ToolFrame>
        );
      },
    },
    [],
  );

  useRenderTool(
    {
      name: "delete_file",
      parameters: z.object({ path: z.string() }),
      render: ({ parameters, status, result }) => {
        if (status !== "complete") return <ToolFrame label="Deleting" detail={parameters?.path ?? ""} />;
        const text = typeof result === "string" ? result : JSON.stringify(result);
        const failed = text.startsWith("Error:");
        return (
          <ToolFrame label={failed ? "Did not delete" : "Deleted"} detail={parameters?.path ?? ""}>
            {failed && <div className="px-3 py-1.5 text-xs text-amber-300">{text}</div>}
          </ToolFrame>
        );
      },
    },
    [],
  );
}
