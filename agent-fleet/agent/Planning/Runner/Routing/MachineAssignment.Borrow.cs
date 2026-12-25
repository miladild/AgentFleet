namespace AgentFleet;

/// <summary>
/// Gives a step the model of a machine that does not hold its files: the hub's for a heavy step, and another machine's for a step
/// whose own model has been gone for too long.
/// </summary>
internal sealed partial class MachineAssignment
{
    // What a probe records when the graphics card guard refused its question.
    private const string CardInUseFailure = "inference_http_409";

    /// <summary>
    /// The hub, when it is to write this heavy step (see PlanRunnerServices.HubWrites) and its model is ready; else null. For a step
    /// the hub is to write, the run log says whether it does, or why not.
    /// </summary>
    internal async Task<string?> HubForHeavyStepAsync(PlanRecord plan, PlanStep step, CancellationToken cancellationToken)
    {
        if (_services.HubName is not { } hub || !_services.HubWrites(plan, step))
        {
            return null;
        }

        string? unavailable = await UnavailableReasonAsync(hub, cancellationToken);
        string? writer = unavailable is null ? hub : null;
        _store.AddEvent(plan.Id, RunEvents.ForStep(step.Id, null, step.Tier, RunEventKind.MachineSelected, unavailable is null
                ? $"The model of {hub} (the hub) writes this heavy step, because plan.heavyStepsOnHub is on. Its files and its check stay on a worker."
                : $"The hub does not write this heavy step, although plan.heavyStepsOnHub is on: {unavailable} The model of its worker writes it.")
            with { ModelNode = writer });
        return writer;
    }

    /// <summary>Notes that the hub's call failed while it wrote a heavy step, so the step goes on with the model of its worker.</summary>
    internal void RecordHeavyStepBackOnWorker(FailedAttempt failed, string? failure) =>
        RecordModelRecoveryRoute(failed, failed.Workspace,
            $"The model call of {failed.FailedNodeName} (the hub) failed ({RunText.Summarize(failure ?? "no reason was given")}), so this heavy step goes on with its worker's model.");

    /// <summary>
    /// Why the machine's model cannot take a step now, as a sentence; null when it can. A machine that is in use by the model lab
    /// counts as ready to the health monitor, but it refuses every request until the lab is done, which can take hours.
    /// </summary>
    internal async Task<string?> UnavailableReasonAsync(string machine, CancellationToken cancellationToken)
    {
        if (_services.Health is null)
        {
            return $"{machine} is not ready.";
        }

        return await ProbeMachineAsync(machine, cancellationToken) switch
        {
            { Failure: NodeHealthSnapshot.InUseByLabJob } => $"the graphics card of {machine} is in use by the model lab.",
            { Ready: true } => null,
            { Failure: CardInUseFailure } => $"the graphics card of {machine} is in use by another model.",
            { Failure: { } failure } => $"{machine} is not ready ({failure}).",
            _ => $"{machine} is not ready."
        };
    }

    /// <summary>
    /// Another machine's model for a step whose own model has been gone since the given time, once that is longer than
    /// limits.modelWaitMinutes. The files stay in the workspace they are in. Null while the step has to wait longer, when it may not
    /// borrow, and when no other model is ready.
    /// </summary>
    internal async Task<string?> BorrowModelAsync(FailedAttempt failed, DateTimeOffset goneSince, CancellationToken cancellationToken)
    {
        TimeSpan gone = _clock.UtcNow() - goneSince;
        if (gone < _limits.ModelWait || !MayBorrow(failed))
        {
            return null;
        }

        foreach ((string lender, string why) in Lenders(failed))
        {
            if (await UnavailableReasonAsync(lender, cancellationToken) is null)
            {
                RecordModelRecoveryRoute(failed, lender,
                    $"The model of {failed.FailedNodeName} has been gone for {Duration(gone)}, so this step borrows the model of {lender}: {why}. " +
                    $"Its files stay on {failed.Workspace ?? "the selected worker"}.");
                return lender;
            }
        }

        return null;
    }

    /// <summary>Cuts a wait for the step's own model short at the moment the step may borrow another one.</summary>
    internal TimeSpan DelayUntilBorrowing(FailedAttempt failed, DateTimeOffset goneSince, TimeSpan requested)
    {
        TimeSpan left = goneSince + _limits.ModelWait - _clock.UtcNow();
        return left > TimeSpan.Zero && left < requested && MayBorrow(failed) ? left : requested;
    }

    // A step pinned to a machine keeps waiting for that machine. So does a tests step that another machine than its own worker writes
    // (see plan.testWriterNode): its writer is not the step's to change.
    private bool MayBorrow(FailedAttempt failed)
    {
        PlanStep step = failed.Attempt.Step;
        bool writerIsSet = PlanTestsSteps.IsTestsKind(step) &&
            (!SameMachine(failed.FailedModel, failed.Workspace) || TestWriterChoice.Resolve(_services.TestWriterNode?.Invoke()).Kind == TestWriterKind.Node);
        return _services.Fleet is not null && step.Machine is null && !writerIsSet;
    }

    // Who may lend a model, in the order they are asked, and why: the hub for its one last try, when that is allowed and not spent, then
    // the workers of the nearest tiers.
    private IEnumerable<(string Machine, string Why)> Lenders(FailedAttempt failed)
    {
        PlanStep step = failed.Attempt.Step;
        PlanRecord plan = _store.Get(failed.Attempt.Plan.Id) ?? failed.Attempt.Plan;
        if (_services.HubName is { } hub && !SameMachine(hub, failed.FailedModel) && _services.AllowsHubLastTry(plan, step) &&
            !StepPass.Of(plan, step.Id).Any(pass => pass.Used(hub)))
        {
            yield return (hub, "the hub takes its one last try");
        }

        foreach (string tier in (string[])[step.Tier, .. NearestTiersFirst(step.Tier)])
        {
            foreach (FleetNodeDefinition worker in _services.Fleet!.Nodes.Where(node => !node.Fallback && !node.Vision &&
                string.Equals(node.Tier, tier, StringComparison.OrdinalIgnoreCase) && !SameMachine(node.Name, failed.FailedModel)))
            {
                yield return (worker.Name, $"it is a ready worker of the nearest tier ({tier})");
            }
        }
    }

    private static bool SameMachine(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}
