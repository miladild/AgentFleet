import { useRenderTool } from "@copilotkit/react-core/v2";
import { z } from "zod";
import { CodeBlock, ToolFrame } from "./ToolFrame";

export function useFileToolRenderers() {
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
        const text = typeof result === "string" ? result : JSON.stringify(result);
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
        const text = typeof result === "string" ? result : JSON.stringify(result);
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
        const text = typeof result === "string" ? result : JSON.stringify(result);
        return (
          <ToolFrame label="Read file" detail={`${parameters?.path ?? ""}${range}`}>
            <CodeBlock text={text} />
          </ToolFrame>
        );
      },
    },
    [],
  );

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
        const text = typeof result === "string" ? result : JSON.stringify(result);
        const entries = text.split("\n").filter(Boolean);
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
        const prefixed = (text: string, prefix: string) =>
          text
            .split("\n")
            .map((line) => prefix + line)
            .join("\n");
        const diff = (
          <div className="text-xs font-mono">
            {parameters?.oldText && (
              <pre className="px-3 py-2 bg-red-950/30 text-red-300 whitespace-pre-wrap break-words max-h-48 overflow-y-auto">
                {prefixed(parameters.oldText, "- ")}
              </pre>
            )}
            {parameters?.newText && (
              <pre className="px-3 py-2 bg-emerald-950/30 text-emerald-300 whitespace-pre-wrap break-words max-h-48 overflow-y-auto">
                {prefixed(parameters.newText, "+ ")}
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
        const text = typeof result === "string" ? result : JSON.stringify(result);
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
        const text = typeof result === "string" ? result : JSON.stringify(result);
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
        const text = typeof result === "string" ? result : JSON.stringify(result);
        return (
          <ToolFrame label="Found files" detail={detail}>
            <CodeBlock text={text} />
          </ToolFrame>
        );
      },
    },
    [],
  );
}
