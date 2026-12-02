import { useRenderTool } from "@copilotkit/react-core/v2";
import { z } from "zod";
import { PlanCard } from "../plan/PlanCard";
import { ToolFrame } from "./ToolFrame";

const PLAN_MARKER = /\[plan:([0-9a-f]{32})\]/;

/** Registers the chat cards for the plan tools. A saved plan shows as its plan card, and a plan that was not saved shows the reason. */
export function usePlanToolRenderers() {
  useRenderTool(
    {
      name: "propose_plan",
      parameters: z.object({
        title: z.string().optional(),
        goal: z.string().optional(),
        steps: z.array(z.object({ title: z.string().optional() })).optional(),
      }),
      render: ({ parameters, status, result }) => {
        if (status !== "complete") {
          const titles = (parameters?.steps ?? []).map((s) => s?.title).filter(Boolean);
          return (
            <ToolFrame label="Drafting a plan" detail={parameters?.title ?? ""}>
              {titles.length > 0 && (
                <ol className="px-3 py-2 list-decimal pl-7 text-xs text-neutral-400 space-y-0.5">
                  {titles.map((t, i) => (
                    <li key={i}>{t}</li>
                  ))}
                </ol>
              )}
            </ToolFrame>
          );
        }
        const text = typeof result === "string" ? result : JSON.stringify(result);
        const id = PLAN_MARKER.exec(text)?.[1];
        if (!id) {
          // The plan was not saved (for example a diagram with a syntax error the model was told to fix).
          return (
            <ToolFrame label="Plan not saved yet" detail={parameters?.title ?? ""}>
              <div className="px-3 py-2 text-xs text-amber-400 whitespace-pre-wrap">{text}</div>
            </ToolFrame>
          );
        }
        return <PlanCard planId={id} />;
      },
    },
    [],
  );

  useRenderTool(
    {
      name: "blocked_by_plan_mode",
      parameters: z.object({ tool: z.string().optional() }),
      render: ({ parameters }) => (
        <ToolFrame label="Blocked while planning" detail={parameters?.tool ?? ""}>
          <div className="px-3 py-1.5 text-xs text-amber-400">
            Nothing was changed. Plan mode only allows reading until you approve a plan.
          </div>
        </ToolFrame>
      ),
    },
    [],
  );

  useRenderTool(
    {
      name: "get_plan",
      parameters: z.object({ planId: z.string().optional() }),
      render: ({ status }) => (
        <ToolFrame label={status === "complete" ? "Checked the plan" : "Checking the plan"} detail="" />
      ),
    },
    [],
  );

  useRenderTool(
    {
      name: "complete_step",
      parameters: z.object({ planId: z.string().optional(), stepId: z.number().optional(), note: z.string().optional() }),
      render: ({ parameters, status, result }) => {
        const step = parameters?.stepId ?? "";
        if (status !== "complete") return <ToolFrame label={`Verifying step ${step}`} detail="running its verify command" />;
        const text = typeof result === "string" ? result : JSON.stringify(result);
        const ok = /verified and marked done|marked done/.test(text) && !text.startsWith("Error");
        return (
          <ToolFrame label={ok ? `Step ${step} done` : `Step ${step} not done`} detail={ok ? "verified" : "verification failed"}>
            <div className={`px-3 py-1.5 text-xs whitespace-pre-wrap max-h-48 overflow-y-auto ${ok ? "text-emerald-400" : "text-red-400"}`}>
              {text.replace(PLAN_MARKER, "").trim()}
            </div>
          </ToolFrame>
        );
      },
    },
    [],
  );

  useRenderTool(
    {
      name: "fail_step",
      parameters: z.object({ planId: z.string().optional(), stepId: z.number().optional(), reason: z.string().optional() }),
      render: ({ parameters, status }) => (
        <ToolFrame
          label={status === "complete" ? `Stopped at step ${parameters?.stepId ?? ""}` : "Stopping the plan"}
          detail="plan blocked"
        >
          {parameters?.reason && <div className="px-3 py-1.5 text-xs text-red-400 whitespace-pre-wrap">{parameters.reason}</div>}
        </ToolFrame>
      ),
    },
    [],
  );
}
