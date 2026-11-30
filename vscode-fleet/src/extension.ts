import * as vscode from "vscode";
import { backendBase,backendFetch,backendIsOnThisMachine,plansUrl,QUICK_TIMEOUT_MS } from "./backend";
import { canonicalJson,escapeMarkdown,inlineCode } from "./text";
import { planAction,planReport,showPlanStatus } from "./planApi";
import { followPlan,resumePlanWatches,watchPlanLive } from "./planWatch";
import { registerChatContinuation } from "./chatContinuation";
import { FleetLanguageModelProvider } from "./languageModelProvider";
import { PLAN_STATUS_TOOL,RUN_PLAN_TOOL,fleetChatHandler } from "./chatParticipant";

interface PlanToolStep {
  title?: string;
  detail?: string;
  files?: string[];
  verify?: string;
  tier?: string;
  parallelGroup?: string;
}

interface PlanToolInput {
  title?: string;
  goal?: string;
  workingDirectory?: string;
  steps?: PlanToolStep[];
  assumptions?: string[];
  risks?: string[];
}

interface PlanSubmitResult {
  id?: string;
  status?: string;
  title?: string;
  error?: string;
  problems?: string[];
  machines?: string;
}

function planPayload(input: PlanToolInput) {
  // The fleet works on the hub's disk: the workspace folder is the right default only when VS Code runs there too.
  const folder = vscode.workspace.workspaceFolders?.find((candidate) => candidate.uri.scheme === "file");
  const workingDirectory = input.workingDirectory?.trim() || (backendIsOnThisMachine() && folder ? folder.uri.fsPath : undefined);
  return {
    title: input.title,
    goal: input.goal,
    workingDirectory,
    steps: input.steps,
    assumptions: input.assumptions,
    risks: input.risks,
    source: "GitHub Copilot in VS Code",
  };
}

async function submitPlan(
  payload: ReturnType<typeof planPayload>,
  mode: { dryRun?: boolean; approve?: boolean },
  signal?: AbortSignal,
): Promise<{ ok: boolean; body: PlanSubmitResult }> {
  const init: RequestInit = {
    method: "POST",
    headers: { "content-type": "application/json" },
    body: JSON.stringify({ ...payload, ...mode }),
    signal,
  };
  // The dry run is a quick check made while VS Code prepares the call, so it gets the quick limit. The approve call
  // (made in invoke, with the user's cancel signal) has no time limit of its own.
  const res = mode.dryRun ? await backendFetch(plansUrl(), init, QUICK_TIMEOUT_MS) : await fetch(plansUrl(), init);
  const body = (await res.json().catch(() => ({ error: `Fleet backend returned HTTP ${res.status}.` }))) as PlanSubmitResult;
  return { ok: res.ok, body };
}

function planConfirmation(payload: ReturnType<typeof planPayload>, machines?: string): vscode.MarkdownString {
  const lines: string[] = [];
  if (payload.goal) lines.push(escapeMarkdown(payload.goal), "");
  if (payload.workingDirectory) lines.push(`In ${inlineCode(payload.workingDirectory)}`, "");
  (Array.isArray(payload.steps) ? payload.steps : []).forEach((step, index) => {
    const where = [step.tier || "standard", step.parallelGroup ? `at the same time as the other "${step.parallelGroup}" steps` : ""].filter(Boolean).join(", ");
    lines.push(`${index + 1}. ${escapeMarkdown(step.title ?? "Step")} (${where})${step.verify ? `, checked with ${inlineCode(step.verify)}` : ""}`);
  });
  if (machines) lines.push("", `Your machines by tier: ${escapeMarkdown(machines)}.`);
  lines.push(
    "",
    "It starts now and runs in the background on your machines, each step checked with its command before the next begins. " +
      "A failing check goes back to the model in the same conversation, and a step that stops improving may move up to the hub model when the plan's recovery choice allows it; the requested tier stays the same. In Live, you can choose another configured machine for a waiting or failed step before its next attempt. VS Code shows live progress, and `@fleet /status` prints the full report in chat.",
  );
  return new vscode.MarkdownString(lines.join("\n"));
}

// Plans the user was shown and allowed to start. A plan the dialog never showed (the backend was down while VS Code
// prepared the call, or the plan had problems) is at most saved to wait for approval, never started.
const confirmedPlans = new Set<string>();

export class RunPlanTool implements vscode.LanguageModelTool<PlanToolInput> {
  async prepareInvocation(
    options: vscode.LanguageModelToolInvocationPrepareOptions<PlanToolInput>,
  ): Promise<vscode.PreparedToolInvocation> {
    const payload = planPayload(options.input);
    let machines: string | undefined;
    try {
      const review = await submitPlan(payload, { dryRun: true });
      if (!review.ok) return { invocationMessage: "Checking the plan with Agent Fleet" };
      machines = review.body.machines;
    } catch {
      return { invocationMessage: "Sending the plan to Agent Fleet" };
    }

    confirmedPlans.add(canonicalJson(options.input));
    return {
      invocationMessage: `Starting "${payload.title ?? "the plan"}" on Agent Fleet`,
      confirmationMessages: { title: `Run "${payload.title ?? "this plan"}" on your Agent Fleet?`, message: planConfirmation(payload, machines) },
    };
  }

  async invoke(
    options: vscode.LanguageModelToolInvocationOptions<PlanToolInput>,
    token: vscode.CancellationToken,
  ): Promise<vscode.LanguageModelToolResult> {
    const approve = confirmedPlans.delete(canonicalJson(options.input));
    const payload = planPayload(options.input);
    const controller = new AbortController();
    const cancellation = token.onCancellationRequested(() => controller.abort());
    let text: string;
    try {
      const { ok, body } = await submitPlan(payload, { approve }, controller.signal);
      if (!ok || !body.id) {
        const problems = body.problems?.length ? body.problems : [body.error ?? "The fleet did not accept the plan."];
        text =
          "Agent Fleet did not accept the plan, because it would fail when it runs:\n" +
          problems.map((problem) => `- ${problem}`).join("\n") +
          (body.machines ? `\n\nThe user's machines by tier: ${body.machines}.` : "") +
          `\n\nFix these and call ${RUN_PLAN_TOOL} again with the whole plan.`;
      } else if (body.status === "approved" || body.status === "running") {
        await followPlan(body.id);
        text =
          `Agent Fleet accepted the plan "${body.title}" (id ${body.id}) and started it. It runs in the background on the user's ` +
          "machines, each step checked with its verify command before the next begins. A failing check goes back to the model " +
          "in the same conversation, and a step that stops improving may move up to the hub model when the plan's recovery " +
          "choice allows it; the requested tier stays the same, and the user can choose another configured machine in Live. " +
          "A step that still fails stops the plan as blocked " +
          "without undoing anything. Tell the user in a sentence or two that VS Code will keep showing its progress and that " +
          "`@fleet /status` prints the full report in chat. Do not carry out the steps yourself.";
      } else {
        text =
          `Agent Fleet saved the plan "${body.title}" (id ${body.id}); it waits for the user's approval. Tell the user to ` +
          "approve it with `@fleet /status` (Approve and run) or in the fleet's Plans panel. Do not carry out the steps yourself.";
      }
    } catch (error) {
      text =
        `Could not reach the Agent Fleet backend at ${backendBase()}: ${error}. Tell the user to start Agent Fleet ` +
        "(Start Agent Fleet) or to check the agentFleet.backendUrl setting.";
    } finally {
      cancellation.dispose();
    }

    return new vscode.LanguageModelToolResult([new vscode.LanguageModelTextPart(text)]);
  }
}

class PlanStatusTool implements vscode.LanguageModelTool<{ planId?: string }> {
  prepareInvocation(): vscode.PreparedToolInvocation {
    return { invocationMessage: "Asking Agent Fleet how the plan is going" };
  }

  async invoke(options: vscode.LanguageModelToolInvocationOptions<{ planId?: string }>): Promise<vscode.LanguageModelToolResult> {
    let text: string;
    try {
      const { report, others } = await planReport(options.input.planId);
      text =
        report +
        (others.length > 0
          ? "\n\nOther plans: " + others.map((other) => `${other.title} (${other.status.replace("-", " ")}, ${other.stepsDone} of ${other.stepsTotal} steps, id ${other.id})`).join("; ")
          : "");
    } catch (error) {
      text = `Could not reach the Agent Fleet backend at ${backendBase()}: ${error}.`;
    }
    return new vscode.LanguageModelToolResult([new vscode.LanguageModelTextPart(text)]);
  }
}

export function activate(context: vscode.ExtensionContext) {
  resumePlanWatches(context.globalState);
  context.subscriptions.push(vscode.lm.registerLanguageModelChatProvider("agent-fleet", new FleetLanguageModelProvider()));
  const participant = vscode.chat.createChatParticipant("agent-fleet.fleet", fleetChatHandler);
  context.subscriptions.push(
    participant,
    vscode.lm.registerTool(RUN_PLAN_TOOL, new RunPlanTool()),
    vscode.lm.registerTool(PLAN_STATUS_TOOL, new PlanStatusTool()),
  );

  registerChatContinuation(context);

  // The buttons under a proposed plan. Approving starts the backend's plan runner, which carries
  // the plan out in the background; there is nothing for the chat to resume, so the confirmation
  // offers a live status view instead.
  context.subscriptions.push(
    vscode.commands.registerCommand("agentFleet.approvePlan", async (planId: string) => {
      const res = await planAction(planId, "approve");
      if (!res) return;
      if (!res.ok) {
        const body = (await res.json().catch(() => ({}))) as { error?: string };
        void vscode.window.showErrorMessage(body.error ?? "Could not approve the plan.");
        return;
      }
      await followPlan(planId);
      const choice = await vscode.window.showInformationMessage(
        "Plan approved. Its live view is open, and VS Code will keep showing progress while it runs.",
        "Show status",
      );
      if (choice === "Show status") await showPlanStatus(planId);
    }),
    vscode.commands.registerCommand("agentFleet.watchPlan", (planId?: string | null, contextId?: string) =>
      watchPlanLive(typeof planId === "string" ? planId : undefined, typeof contextId === "string" ? contextId : undefined),
    ),
    vscode.commands.registerCommand("agentFleet.rejectPlan", async (planId: string) => {
      const res = await planAction(planId, "reject");
      if (res?.ok) void vscode.window.showInformationMessage("Plan rejected. Nothing was changed.");
    }),
    vscode.commands.registerCommand("agentFleet.stopPlan", async (planId: string) => {
      const res = await planAction(planId, "stop");
      if (res?.ok) void vscode.window.showInformationMessage("Plan stopped.");
    }),
    vscode.commands.registerCommand("agentFleet.showPlan", (planId: string) => showPlanStatus(planId)),
  );
}

export function deactivate() {}
