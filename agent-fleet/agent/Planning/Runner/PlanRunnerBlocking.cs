using System.Text.RegularExpressions;

namespace AgentFleet;

// Ending an attempt that cannot go on: parked or blocked, and the reason shown.
internal sealed partial class PlanRunner
{
    private void ParkForUnknown(PlanRecord plan, PlanStep step, int attempt, Exception? exception, string? failure)
    {
        string exceptionName = exception?.GetType().Name ?? "unclassified failure";
        string message = string.IsNullOrWhiteSpace(exception?.Message) ? failure ?? "No failure message was recorded." : exception.Message;
        string reason = $"Automatic retries stopped after five unknown failures ({exceptionName}: {Summarize(message)}). Review the run log before approving another attempt.";
        _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.ModelFailed, step.Tier,
            detail: reason);
        ParkStep(plan, step, reason, "unknown-failure");
    }

    private void ParkForEnvironment(
        PlanRecord plan,
        PlanStep step,
        int attempt,
        string tier,
        string? node,
        string output,
        string cause)
    {
        string reason = $"Environment issue: {cause} Automatic retries stopped because the selected worker workspace cannot execute or verify this step. Configure or repair that worker, then retry the step.\n\nCheck output:\n{output}";
        _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.CheckFailed, tier, node, reason);
        _logger.LogWarning("Plan {PlanId} step {StepId} stopped early because its check needs unavailable tooling: {Cause}", plan.Id, step.Id, cause);
        ParkStep(plan, step, reason, "environment");
    }

    private void BlockForDeadline(PlanRecord plan, PlanStep step, int attempt, bool deferPlanBlock)
    {
        string deadline = plan.RunDeadlineUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz") ?? "the plan deadline";
        string reason = $"The plan reached its run deadline ({deadline}). The current step was not started again. Review the run log and approve the plan to continue with a fresh deadline.";
        _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.RunDeadlineExceeded, step.Tier,
            detail: reason, modelNode: null, workspaceNode: step.Machine);
        _store.Update(plan.Id, current => FleetPlanStoreSteps.With(current, step.Id, currentStep => currentStep with
        {
            Status = StepStatus.Failed,
            Note = reason
        }) with { Status = deferPlanBlock ? PlanStatus.Running : PlanStatus.Blocked });
        if (!deferPlanBlock) AddBlockedEvent(plan.Id, step, reason);
        Notify(plan, "plan-deadline", step, "run-deadline");
    }

    private void ParkForStepClock(PlanRecord plan, PlanStep step, int attempt, TimeSpan worked, StepCheckpoint? best)
    {
        string kept = best is null
            ? string.Empty
            : $" The project is left as it was after its best round (round {best.Round}, {best.Score.Describe()}).";
        string reason = $"Step {step.Id} ({step.Title}) used its {(int)_stepClock.TotalMinutes} minutes of working time ({(int)worked.TotalMinutes} minutes of model calls and checks) " +
                        $"without passing its check, so it was not started again.{kept} Review the run log; retrying the step gives it a fresh clock.";
        _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.StepTimeLimit, step.Tier,
            detail: reason, modelNode: null, workspaceNode: step.Machine);
        ParkStep(plan, step, reason, "working-time");
    }

    private static string? EnvironmentBlockReason(string output)
    {
        if (output.StartsWith("Blocked by unattended plan policy:", StringComparison.OrdinalIgnoreCase))
        {
            return "the requested command exceeds the local-only capabilities allowed during unattended plan retries";
        }

        if (output.StartsWith("Worker workspace unavailable:", StringComparison.OrdinalIgnoreCase))
        {
            return "the selected worker workspace could not complete verification or sync changes to the hub";
        }

        if (Regex.IsMatch(output,
                @"(?:No compatible \.NET SDK (?:was|could be) found|No \.NET SDKs? were found|NETSDK1045|MSB4236)",
                RegexOptions.IgnoreCase))
        {
            return "the required .NET SDK is not installed or cannot be selected on the selected worker.";
        }

        Match missing = Regex.Match(output,
            @"(?:the term\s+)?(?:'|""|“|”)?(?<program>[\w.+-]+)(?:'|""|“|”)?\s+is not recognized as (?:an internal or external command|the name)|(?:^|[\r\n])[^\r\n]*?\b(?<unix>dotnet|node|npm|npx|yarn|pnpm|python(?:3)?|py)\s*:\s*(?:command not found|not found)",
            RegexOptions.IgnoreCase);
        string? program = missing.Success
            ? missing.Groups["program"].Success ? missing.Groups["program"].Value : missing.Groups["unix"].Value
            : null;
        if (program is not null && IsRuntimeProgram(program))
        {
            return $"the required {program} executable is missing from the selected worker's PATH.";
        }

        return null;
    }

    internal static bool IsRuntimeProgram(string program) =>
        program.Equals("dotnet", StringComparison.OrdinalIgnoreCase) ||
        program.Equals("node", StringComparison.OrdinalIgnoreCase) ||
        program.Equals("npm", StringComparison.OrdinalIgnoreCase) ||
        program.Equals("npx", StringComparison.OrdinalIgnoreCase) ||
        program.Equals("yarn", StringComparison.OrdinalIgnoreCase) ||
        program.Equals("pnpm", StringComparison.OrdinalIgnoreCase) ||
        program.Equals("python", StringComparison.OrdinalIgnoreCase) ||
        program.Equals("python3", StringComparison.OrdinalIgnoreCase) ||
        program.Equals("py", StringComparison.OrdinalIgnoreCase);

    private static bool IsToolchainEnvironmentIssue(string reason) =>
        reason.StartsWith("the required .NET SDK", StringComparison.OrdinalIgnoreCase) ||
        reason.StartsWith("the required ", StringComparison.OrdinalIgnoreCase) &&
        reason.Contains(" executable is missing", StringComparison.OrdinalIgnoreCase);

    private void AddBlockedEvent(string planId, PlanStep step, string? reason = null)
    {
        reason ??= $"Step {step.Id} ({step.Title}) did not pass after {MaxAttemptsPerStep} attempts.";
        if (_recorder is not null && ContextFor(planId) is { } contextId && _store.Get(planId) is { } blockedPlan)
        {
            _recorder.StepBlocked(contextId, blockedPlan, step, reason);
        }

        _store.AddEvent(planId, step.Id, null, RunEventKind.PlanBlocked, detail: reason);
        _logger.LogWarning("Plan {PlanId} is blocked at step {StepId} ({Title}).", planId, step.Id, step.Title);
    }
}
