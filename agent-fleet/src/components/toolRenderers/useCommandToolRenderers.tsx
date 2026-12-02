import { useRenderTool } from "@copilotkit/react-core/v2";
import { z } from "zod";
import { CodeBlock, ToolFrame } from "./ToolFrame";

/** Registers the chat cards for the git, shell command and HTTP request tools. Each card shows the call while it runs and the result once it finishes, in red when it failed. */
export function useCommandToolRenderers() {
  useRenderTool(
    {
      name: "run_git_command",
      parameters: z.object({
        repositoryPath: z.string(),
        arguments: z.string(),
      }),
      render: ({ parameters, status, result }) => {
        const cmd = `git ${parameters?.arguments ?? ""}`;
        if (status !== "complete") {
          return <ToolFrame label="Running git" detail={parameters?.repositoryPath ?? ""}>
            <CodeBlock text={cmd} />
          </ToolFrame>;
        }
        const text = typeof result === "string" ? result : JSON.stringify(result);
        const failed = text.startsWith("Error:") || /Exit code: [^0]/.test(text);
        return (
          <ToolFrame label="Ran git" detail={parameters?.repositoryPath ?? ""}>
            <CodeBlock text={cmd} />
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
      name: "run_command",
      parameters: z.object({
        command: z.string(),
        workingDirectory: z.string().optional(),
      }),
      render: ({ parameters, status, result }) => {
        if (status !== "complete") {
          return (
            <ToolFrame label="Running command" detail={parameters?.workingDirectory ?? ""}>
              {parameters?.command && <CodeBlock text={parameters.command} />}
            </ToolFrame>
          );
        }
        const text = typeof result === "string" ? result : JSON.stringify(result);
        const failed = text.startsWith("Error:") || /Exit code: [^0]/.test(text);
        return (
          <ToolFrame
            label={failed ? "Command failed" : "Ran command"}
            detail={parameters?.workingDirectory ?? ""}
          >
            {parameters?.command && <CodeBlock text={parameters.command} />}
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
      name: "project_overview",
      parameters: z.object({ path: z.string(), depth: z.number().optional() }),
      render: ({ parameters, status, result }) => {
        if (status !== "complete") return <ToolFrame label="Looking over the project" detail={parameters?.path ?? ""} />;
        const text = typeof result === "string" ? result : JSON.stringify(result);
        return (
          <ToolFrame label={text.startsWith("Error:") ? "Could not read the project" : "Looked over the project"} detail={parameters?.path ?? ""}>
            <CodeBlock text={text} />
          </ToolFrame>
        );
      },
    },
    [],
  );

  useRenderTool(
    {
      name: "http_request",
      parameters: z.object({ url: z.string(), method: z.string().optional(), headers: z.string().optional(), body: z.string().optional() }),
      render: ({ parameters, status, result }) => {
        const call = `${(parameters?.method ?? "GET").toUpperCase()} ${parameters?.url ?? ""}`;
        if (status !== "complete") {
          return (
            <ToolFrame label="Calling an API" detail={call}>
              {parameters?.body && <CodeBlock text={parameters.body} />}
            </ToolFrame>
          );
        }
        const text = typeof result === "string" ? result : JSON.stringify(result);
        const code = /^HTTP (\d{3})/.exec(text)?.[1];
        const failed = text.startsWith("Error:") || (code !== undefined && Number(code) >= 400);
        return (
          <ToolFrame label={failed ? `API call failed${code ? ` (${code})` : ""}` : `API answered ${code ?? ""}`} detail={call}>
            {parameters?.body && <CodeBlock text={parameters.body} />}
            <div className={`border-t border-neutral-800 ${failed ? "text-red-300" : ""}`}>
              <CodeBlock text={text} />
            </div>
          </ToolFrame>
        );
      },
    },
    [],
  );
}
