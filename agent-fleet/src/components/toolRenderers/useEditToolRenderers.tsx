import { useRenderTool } from "@copilotkit/react-core/v2";
import { z } from "zod";
import { CodeBlock, ToolFrame } from "./ToolFrame";
import { resultText } from "./toolResultText";

const prefixLines = (text: string, prefix: string) =>
  text
    .split("\n")
    .map((line) => prefix + line)
    .join("\n");

export function useEditFileRenderer() {
  useRenderTool(
    {
      name: "edit_file",
      parameters: z.object({
        path: z.string(),
        oldText: z.string(),
        newText: z.string(),
        replaceAll: z.boolean().optional(),
      }),
      render: ({ parameters, status, result }) => {
        const diff = (
          <div className="text-xs font-mono">
            {parameters?.oldText && (
              <pre className="px-3 py-2 bg-red-950/30 text-red-300 whitespace-pre-wrap break-words max-h-48 overflow-y-auto">
                {prefixLines(parameters.oldText, "- ")}
              </pre>
            )}
            {parameters?.newText && (
              <pre className="px-3 py-2 bg-emerald-950/30 text-emerald-300 whitespace-pre-wrap break-words max-h-48 overflow-y-auto">
                {prefixLines(parameters.newText, "+ ")}
              </pre>
            )}
          </div>
        );
        if (status !== "complete") {
          return (
            <ToolFrame label="Editing file" detail={parameters?.path ?? ""}>
              {diff}
            </ToolFrame>
          );
        }
        const text = resultText(result);
        const failed = text.startsWith("Error:");
        return (
          <ToolFrame label={failed ? "Edit failed" : "Edited file"} detail={parameters?.path ?? ""}>
            {diff}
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

export function useSearchFilesRenderer() {
  useRenderTool(
    {
      name: "search_files",
      parameters: z.object({
        pattern: z.string(),
        path: z.string().optional(),
        fileGlob: z.string().optional(),
        ignoreCase: z.boolean().optional(),
      }),
      render: ({ parameters, status, result }) => {
        const detail = `/${parameters?.pattern ?? ""}/${parameters?.fileGlob ? ` in ${parameters.fileGlob}` : ""}`;
        if (status !== "complete") {
          return <ToolFrame label="Searching files" detail={detail} />;
        }
        const text = resultText(result);
        const failed = text.startsWith("Error:");
        return (
          <ToolFrame label={failed ? "Search failed" : "Searched files"} detail={detail}>
            <CodeBlock text={text} />
          </ToolFrame>
        );
      },
    },
    [],
  );
}

export function useFindFilesRenderer() {
  useRenderTool(
    {
      name: "find_files",
      parameters: z.object({
        pattern: z.string(),
        path: z.string().optional(),
      }),
      render: ({ parameters, status, result }) => {
        const detail = parameters?.pattern ?? "";
        if (status !== "complete") {
          return <ToolFrame label="Finding files" detail={detail} />;
        }
        return (
          <ToolFrame label="Found files" detail={detail}>
            <CodeBlock text={resultText(result)} />
          </ToolFrame>
        );
      },
    },
    [],
  );
}
