import * as vscode from "vscode";
import { clip,escapeMarkdown,toolOutputFence,toolResultText } from "./text";
import { PLAN_MARKER } from "./planApi";

function toolArgumentSummary(argsText: string): string {
  try {
    const args = JSON.parse(argsText) as Record<string, unknown>;
    const visibleKeys = ["path", "pattern", "fileGlob", "url", "repositoryPath", "query", "language", "workingDirectory", "planId"];
    const values = visibleKeys.flatMap((key) => {
      if (typeof args[key] !== "string" || !(args[key] as string).trim()) return [];
      let value = (args[key] as string).replace(/\s+/g, " ");
      if (key === "url") {
        try {
          const url = new URL(value);
          url.username = "";
          url.password = "";
          url.search = "";
          url.hash = "";
          value = url.toString();
        } catch {
          value = "(URL omitted)";
        }
      }
      return [`${key}=${escapeMarkdown(value.slice(0, 180))}`];
    });
    return values.length > 0 ? values.join(" · ") : "arguments omitted";
  } catch {
    return "arguments omitted";
  }
}

export function showToolResult(stream: vscode.ChatResponseStream, name: string, argsText: string, result: unknown): void {
  const text = toolResultText(result).trim();
  const visible = clip(text || "The tool returned no text.", 1800);
  const fence = toolOutputFence(visible);
  stream.markdown(
    `\n\n**Tool: \`${escapeMarkdown(name)}\`** — ${toolArgumentSummary(argsText)}\n\n` +
      `${fence}text\n${visible}\n${fence}\n\n`,
  );
}

// Shows a proposed plan as markdown with approve and reject buttons. Without this, VS Code only
// ever saw the model's two-sentence summary of the plan, not the plan.
export function showPlanProposal(stream: vscode.ChatResponseStream, resultText: string): void {
  const id = PLAN_MARKER.exec(resultText)?.[1];
  if (!id) return; // the plan was not saved (for example a diagram error): the model will retry
  const start = resultText.indexOf("\n# ");
  const markdown = (start >= 0 ? resultText.slice(start + 1) : resultText).replace(PLAN_MARKER, "").trim();
  stream.markdown(`\n\n---\n\n${markdown}\n\n`);
  stream.button({ command: "agentFleet.approvePlan", title: "Approve and run", arguments: [id] });
  stream.button({ command: "agentFleet.rejectPlan", title: "Reject", arguments: [id] });
  stream.button({ command: "agentFleet.watchPlan", title: "Watch it live", arguments: [id] });
}
