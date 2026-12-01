import { useRenderTool } from "@copilotkit/react-core/v2";
import { z } from "zod";
import { CodeBlock, ToolFrame } from "./ToolFrame";
import { resultText } from "./toolResultText";
import { useEditFileRenderer, useFindFilesRenderer, useSearchFilesRenderer } from "./useEditToolRenderers";

/** Registers how the file and sandbox tools look in the chat. */
export function useFileToolRenderers() {
  useSandboxRenderer();
  useWriteFileRenderer();
  useReadFileRenderer();
  useListDirectoryRenderer();
  useEditFileRenderer();
  useSearchFilesRenderer();
  useFindFilesRenderer();
}

function useSandboxRenderer() {
  useRenderTool(
    {
      name: "run_sandboxed_code",
      parameters: z.object({
        language: z.string(),
        code: z.string(),
      }),
      render: ({ parameters, status, result }) => {
        const lang = parameters?.language ?? "code";
        if (status !== "complete") {
          return (
            <ToolFrame label={`Running ${lang} in sandbox`} detail="throwaway container">
              {parameters?.code && <CodeBlock text={parameters.code} />}
            </ToolFrame>
          );
        }
        const text = resultText(result);
        const failed = text.startsWith("Error:") || /Exit code: [^0]/.test(text);
        return (
          <ToolFrame
            label={`Ran ${lang} in sandbox`}
            detail={failed ? "failed" : "exit code 0"}
          >
            {parameters?.code && <CodeBlock text={parameters.code} />}
            <div className={`px-3 py-2 border-t border-neutral-800 text-xs whitespace-pre-wrap ${failed ? "text-red-400" : "text-emerald-400"}`}>
              {text}
            </div>
          </ToolFrame>
        );
      },
    },
    [],
  );
}

function useWriteFileRenderer() {
  useRenderTool(
    {
      name: "write_file",
      parameters: z.object({
        path: z.string(),
        content: z.string(),
      }),
      render: ({ parameters, status, result }) => {
        if (status !== "complete") {
          return (
            <ToolFrame label="Writing file" detail={parameters?.path ?? ""}>
              {parameters?.content && <CodeBlock text={parameters.content} />}
            </ToolFrame>
          );
        }
        const text = resultText(result);
        const failed = text.startsWith("Error:");
        return (
          <ToolFrame
            label={failed ? "Failed to write file" : "Wrote file"}
            detail={parameters?.path ?? ""}
          >
            {parameters?.content && <CodeBlock text={parameters.content} />}
            <div className={`px-3 py-1.5 border-t border-neutral-800 text-xs ${failed ? "text-red-400" : "text-emerald-400"}`}>
              {text}
            </div>
          </ToolFrame>
        );
      },
    },
    [],
  );
}

function useReadFileRenderer() {
  useRenderTool(
    {
      name: "read_file",
      parameters: z.object({
        path: z.string(),
        startLine: z.number().optional(),
        endLine: z.number().optional(),
      }),
      render: ({ parameters, status, result }) => {
        const range =
          parameters?.startLine || parameters?.endLine
            ? ` (lines ${parameters?.startLine ?? 1}-${parameters?.endLine ?? "end"})`
            : "";
        if (status !== "complete") {
          return <ToolFrame label="Reading file" detail={`${parameters?.path ?? ""}${range}`} />;
        }
        return (
          <ToolFrame label="Read file" detail={`${parameters?.path ?? ""}${range}`}>
            <CodeBlock text={resultText(result)} />
          </ToolFrame>
        );
      },
    },
    [],
  );
}

function useListDirectoryRenderer() {
  useRenderTool(
    {
      name: "list_directory",
      parameters: z.object({
        path: z.string(),
      }),
      render: ({ parameters, status, result }) => {
        if (status !== "complete") {
          return <ToolFrame label="Listing directory" detail={parameters?.path ?? ""} />;
        }
        const entries = resultText(result).split("\n").filter(Boolean);
        return (
          <ToolFrame label="Listed directory" detail={parameters?.path ?? ""}>
            <ul className="px-3 py-2 text-xs text-neutral-300 space-y-0.5">
              {entries.map((entry, i) => (
                <li key={i} className={entry.endsWith("/") ? "text-sky-400" : ""}>
                  {entry}
                </li>
              ))}
            </ul>
          </ToolFrame>
        );
      },
    },
    [],
  );
}
