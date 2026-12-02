import * as vscode from "vscode";
import { QUICK_TIMEOUT_MS, backendBase, backendFetch, backendIsOnThisMachine, plansUrl } from "./backend";
import { RUN_PLAN_TOOL } from "./chatParticipant";
import { PLAN_STATUS, planReport, statusWords } from "./planApi";
import { followPlan } from "./planWatch";
import { isObject } from "./guards";
import { canonicalJson, escapeMarkdown, inlineCode } from "./text";

// The language model tools Copilot and other chat models get: run a finished plan on the fleet, and ask how it is going.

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

// The fleet's answer to a plan submission, keeping only the fields this file reads and only when each has its type.
function submitResultOf(value: unknown): PlanSubmitResult {
  if (!isObject(value)) return {};
  const { id, status, title, error, problems, machines } = value;
  return {
    id: typeof id === "string" ? id : undefined,
    status: typeof status === "string" ? status : undefined,
    title: typeof title === "string" ? title : undefined,
    error: typeof error === "string" ? error : undefined,
    problems: Array.isArray(problems) && problems.every((problem) => typeof problem === "string") ? problems : undefined,
    machines: typeof machines === "string" ? machines : undefined,
  };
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
  const body = submitResultOf(await res.json().catch(() => ({ error: `Fleet backend returned HTTP ${res.status}.` })));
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

/**
 * The language model tool that sends a plan to the fleet. The plan starts only when the user confirms the dialog that
 * prepareInvocation shows; otherwise the fleet saves it to wait for approval.
 */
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
    const text = await sendPlan(options.input, approve, token);
    return new vscode.LanguageModelToolResult([new vscode.LanguageModelTextPart(text)]);
  }
}

// Sends the plan to the fleet (started when the user confirmed it, saved for approval otherwise) and returns what the
// model is told about the outcome.
async function sendPlan(input: PlanToolInput, approve: boolean, token: vscode.CancellationToken): Promise<string> {
  const payload = planPayload(input);
  const controller = new AbortController();
  const cancellation = token.onCancellationRequested(() => controller.abort());
  try {
    const { ok, body } = await submitPlan(payload, { approve }, controller.signal);
    return await describeSubmission(ok, body);
  } catch (error) {
    return (
      `Could not reach the Agent Fleet backend at ${backendBase()}: ${error}. Tell the user to start Agent Fleet ` +
      "(Start Agent Fleet) or to check the agentFleet.backendUrl setting."
    );
  } finally {
    cancellation.dispose();
  }
}

async function describeSubmission(ok: boolean, body: PlanSubmitResult): Promise<string> {
  if (!ok || !body.id) return refusalText(body);
  if (body.status === PLAN_STATUS.approved || body.status === PLAN_STATUS.running) {
    await followPlan(body.id);
    return (
      `Agent Fleet accepted the plan "${body.title}" (id ${body.id}) and started it. It runs in the background on the user's ` +
      "machines, each step checked with its verify command before the next begins. A failing check goes back to the model " +
      "in the same conversation, and a step that stops improving may move up to the hub model when the plan's recovery " +
      "choice allows it; the requested tier stays the same, and the user can choose another configured machine in Live. " +
      "A step that still fails stops the plan as blocked " +
      "without undoing anything. Tell the user in a sentence or two that VS Code will keep showing its progress and that " +
      "`@fleet /status` prints the full report in chat. Do not carry out the steps yourself."
    );
  }
  return (
    `Agent Fleet saved the plan "${body.title}" (id ${body.id}); it waits for the user's approval. Tell the user to ` +
    "approve it with `@fleet /status` (Approve and run) or in the fleet's Plans panel. Do not carry out the steps yourself."
  );
}

// The text the model gets when the fleet refuses the plan: why, and that the plan must be fixed and sent again.
function refusalText(body: PlanSubmitResult): string {
  const problems = body.problems?.length ? body.problems : [body.error ?? "The fleet did not accept the plan."];
  return (
    "Agent Fleet did not accept the plan, because it would fail when it runs:\n" +
    problems.map((problem) => `- ${problem}`).join("\n") +
    (body.machines ? `\n\nThe user's machines by tier: ${body.machines}.` : "") +
    `\n\nFix these and call ${RUN_PLAN_TOOL} again with the whole plan.`
  );
}

/**
 * The language model tool that reports how a plan is going: the report for the given plan, or for the plan that matters
 * most when none is given, followed by the other plans.
 */
export class PlanStatusTool implements vscode.LanguageModelTool<{ planId?: string }> {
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
          ? "\n\nOther plans: " + others.map((other) => `${other.title} (${statusWords(other.status)}, ${other.stepsDone} of ${other.stepsTotal} steps, id ${other.id})`).join("; ")
          : "");
    } catch (error) {
      text = `Could not reach the Agent Fleet backend at ${backendBase()}: ${error}.`;
    }
    return new vscode.LanguageModelToolResult([new vscode.LanguageModelTextPart(text)]);
  }
}
