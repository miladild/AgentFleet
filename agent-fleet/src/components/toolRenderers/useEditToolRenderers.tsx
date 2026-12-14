import { useRenderTool } from "@copilotkit/react-core/v2";
import { z } from "zod";
import { CodeBlock, ToolFrame, ToolOutput } from "./ToolFrame";
import { resultText } from "./toolResultText";

const prefixLines = (text: string, prefix: string) =>
  text
    .split("\n")
    .map((line) => prefix + line)
    .join("\n");

/** Registers the chat card for edit_file: the old and new text as a diff, then the result, in red when the edit did not apply. */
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
          <div className="tool-diff">
            {parameters?.oldText && <pre className="tool-diff-del">{prefixLines(parameters.oldText, "- ")}</pre>}
            {parameters?.newText && <pre className="tool-diff-add">{prefixLines(parameters.newText, "+ ")}</pre>}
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
            <ToolOutput text={text} tone={failed ? "bad" : "ok"} />
          </ToolFrame>
        );
      },
    },
    [],
  );
}

/** Registers the chat card for search_files: the pattern while it runs, then the matches or the error. */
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

/** Registers the chat card for find_files: the pattern while it runs, then the list of matching files. */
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
