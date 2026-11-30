"use client";

import { useDefaultRenderTool } from "@copilotkit/react-core/v2";
import { useCommandToolRenderers } from "./toolRenderers/useCommandToolRenderers";
import { useFileMoveAndDeleteRenderers } from "./toolRenderers/useFileMoveAndDeleteRenderers";
import { useFileToolRenderers } from "./toolRenderers/useFileToolRenderers";
import { usePlanToolRenderers } from "./toolRenderers/usePlanToolRenderers";
import { CodeBlock, ToolFrame } from "./toolRenderers/ToolFrame";

/** Registers renderers for the fleet's tools, replacing plain prose descriptions
 * with a small code-block-style view (path/language header, output or new content
 * below), so tool activity reads more like an editor's inline diffs than
 * a wall of text, plus one fallback for every other tool (MCP servers, command
 * tools). Must render inside the CopilotKit provider. */
export function ToolRenderers() {
  useFileToolRenderers();
  usePlanToolRenderers();
  useCommandToolRenderers();
  useFileMoveAndDeleteRenderers();
  // Every other tool (MCP servers, the user's own command tools): the same frame, with what it was called with and
  // what came back, instead of CopilotKit's generic card.
  useDefaultRenderTool(
    {
      render: ({ name, parameters, status, result }) => {
        const args = parameters && typeof parameters === "object" ? (parameters as Record<string, unknown>) : {};
        const firstText = Object.values(args).find((value): value is string => typeof value === "string") ?? "";
        const detail = firstText.length > 80 ? `${firstText.slice(0, 80)}...` : firstText;
        const argsText = Object.keys(args).length > 0 ? JSON.stringify(args, null, 2) : "";
        if (status !== "complete") {
          return (
            <ToolFrame label={`Using ${name}`} detail={detail}>
              {argsText && <CodeBlock text={argsText} />}
            </ToolFrame>
          );
        }
        const text = result ?? "";
        const failed = text.startsWith("Error") || /Exit code: [^0]/.test(text);
        return (
          <ToolFrame label={failed ? `${name} reported a problem` : `Used ${name}`} detail={detail}>
            {argsText && (
              <details className="px-3 pt-1.5 text-xs text-neutral-500">
                <summary className="cursor-pointer">what it was asked</summary>
                <CodeBlock text={argsText} />
              </details>
            )}
            <div className={failed ? "text-red-300" : ""}>
              <CodeBlock text={text.length > 6000 ? `${text.slice(0, 6000)}\n\n[... ${text.length - 6000} more characters]` : text} />
            </div>
          </ToolFrame>
        );
      },
    },
    [],
  );

  return null;
}
