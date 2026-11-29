namespace AgentFleet;

// Which machines a step goes to next, and what happens to a round that a failing machine gave no verdict.
internal sealed partial class PlanRunner
{
    /// <summary>Where the next call and the next workspace of a step go, and what failed lately.</summary>
    private sealed class StepRouting(string? modelOverride, string? workspaceOverride, int waits)
    {
        public string? ModelOverride { get; set; } = modelOverride;

        public string? WorkspaceOverride { get; set; } = workspaceOverride;

        public int Waits { get; set; } = waits;

        // Machines that failed since the step last waited or got an answer. A failed call may move to another machine at
        // once, but never to one that failed a moment ago: with the worker and the hub both down that would bounce between
        // them as fast as the refusals come back, instead of waiting.
        public HashSet<string> FailedModels { get; } = new(StringComparer.OrdinalIgnoreCase);

        public HashSet<string> FailedWorkspaces { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A round whose worker workspace could not be staged: another machine of the same tier, or a wait, without using an
    /// attempt. GoesOn is false when the step was parked instead.
    /// </summary>
    private async Task<(bool GoesOn, PlanRecord Plan, PlanStep Step)> RecoverFailedStagingAsync(PlanRecord plan, PlanStep step, int attempt,
        string tier, ModelAttemptResult model, string workspaceFailure, StepRouting routing, IStepSession conversation, int rung, int round,
        CancellationToken cancellationToken)
    {
        if (model.ReroutableWorkspaceFailure)
        {
            routing.FailedWorkspaces.Add(model.Machine ?? string.Empty);
            (string? alternate, string detail) = await SelectRetryMachineAsync(plan, step, tier, cancellationToken);
            if (alternate is not null && routing.FailedWorkspaces.Contains(alternate))
            {
                detail = $"{alternate} failed a moment ago too, so Fleet waits instead of moving between machines that are both down.";
                alternate = null;
            }

            if (alternate is not null)
            {
                routing.WorkspaceOverride = alternate;
                (plan, step) = KeepReplacementMachine(plan, step, alternate);
                _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.RecoveryRouted, tier,
                    node: null,
                    detail: $"Worker staging failed before model tools or edits. {detail}",
                    modelNode: null, workspaceNode: alternate, rung: rung, round: round);
                return (true, plan, step);
            }

            GiveBackAttempt(plan.Id, step.Id, attempt, conversation);
            int waitNumber = ++routing.Waits;
            TimeSpan delay = _transientDelay(waitNumber - 1);
            delay = DelayWithinRunDeadline(plan, delay);
            _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.Waiting, tier, node: model.Machine,
                detail: $"Worker staging failed before model tools or edits ({Summarize(workspaceFailure)}). {detail} Waiting {Duration(delay)} (wait {waitNumber}) before retrying; this does not count as a model attempt.",
                modelNode: null, workspaceNode: model.Machine, rung: rung, round: round);
            await DelayBeforeRetryAsync(delay, cancellationToken);
            routing.FailedWorkspaces.Clear();
            return (true, plan, step);
        }

        ParkForEnvironment(plan, step, attempt, tier, model.Machine, workspaceFailure,
            "the selected worker workspace is not configured or could not be staged");
        return (false, plan, step);
    }
}
