namespace AgentFleet;

/// <summary>
/// Repairs what the machine lacks for the project's checks: runs the environment doctor's install after a failed
/// check, and the project's dependencies on a worker's fresh copy.
/// </summary>
internal sealed class EnvironmentRepairer
{
    private readonly IPlanRunLog _store;
    private readonly PlanStepRunner _commands;
    private readonly PlanRunnerOptions _options;

    /// <summary>Takes the store, the plan tools and the runner options.</summary>
    public EnvironmentRepairer(IPlanRunLog store, PlanStepRunner commands, PlanRunnerOptions options)
    {
        _store = store;
        _commands = commands;
        _options = options;
    }

    /// <summary>
    /// The environment doctor's turn: a failure that is a project dependency the machine lacks gets the project's own
    /// install, once per cause and step, and the check runs again without costing a round. Returns whether to run the
    /// check again, and a note for the model and the log when the fleet could not repair it. The scope is the round's
    /// run-log scope, on the machine the round's workspace ran in.
    /// </summary>
    internal async Task<(bool Rerun, string? Note)> TryRepairEnvironmentAsync(PlanRecord plan, PlanStep step, StepEventScope scope, string output,
        CancellationToken cancellationToken)
    {
        string? root = plan.WorkingDirectory;
        EnvironmentRepair? repair = EnvironmentDoctor.Diagnose(output, root, root is null ? null : EnvironmentDoctor.VirtualEnvironmentPython(root));
        if (repair is null)
        {
            return (false, null);
        }

        if (_store.StepEventsSinceRetry(plan.Id, step.Id).Any(runEvent => runEvent.Kind == RunEventKind.EnvironmentRepaired &&
                string.Equals(runEvent.FailureSignature, repair.Cause, StringComparison.Ordinal)))
        {
            return (false, null);
        }

        if (repair.Command is null)
        {
            _store.AddEvent(scope.PlanId, scope.Event(RunEventKind.EnvironmentRepaired, $"The fleet does not repair this by itself. {repair.Advice}")
                with { FailureClass = "NotRepaired", FailureSignature = repair.Cause });
            return (false, $"Fleet note: {repair.Advice}");
        }

        (bool succeeded, string result) = await _commands.RunRepairCommandAsync(plan, repair.Command, cancellationToken);
        _store.AddEvent(scope.PlanId, scope.Event(RunEventKind.EnvironmentRepaired,
                $"{repair.Advice} `{repair.Command}` {(succeeded ? "succeeded" : "failed")}: {RunText.Summarize(result)}")
            with { FailureClass = succeeded ? "Repaired" : "RepairFailed", FailureSignature = repair.Cause });
        return succeeded
            ? (true, null)
            : (false, $"Fleet note: `{repair.Command}` was run to install what the project declares and failed: {RunText.Summarize(result)}");
    }

    /// <summary>
    /// Installs the project's dependencies on a worker's fresh copy, once for each plan and machine. Without it the
    /// model's first test run fails on a missing package, and the model installs a package the project never asked for
    /// (measured in runs). A failure is only recorded; the check's own failure is repaired as before.
    /// </summary>
    internal async Task PrepareWorkerDependenciesAsync(PlanRecord plan, StepEventScope scope, IWorkerWorkspaceSession worker,
        CancellationToken cancellationToken)
    {
        const string failed = "node-modules-setup";
        if (!_options.Harness.EnablePrepareDependencies || EnvironmentDoctor.Setup(plan.WorkingDirectory) is not { Command: { } command } setup ||
            (_store.Get(plan.Id)?.Events ?? []).Any(runEvent => runEvent.Kind == RunEventKind.EnvironmentRepaired &&
                string.Equals(runEvent.WorkspaceNode, scope.WorkspaceNode, StringComparison.OrdinalIgnoreCase) &&
                (runEvent.FailureSignature == setup.Cause || runEvent.FailureSignature == failed)))
        {
            return;
        }

        bool succeeded;
        string result;
        using (worker.Enter())
        {
            (succeeded, result) = await _commands.RunRepairCommandAsync(plan, command, cancellationToken);
        }

        _store.AddEvent(scope.PlanId, scope.Event(RunEventKind.EnvironmentRepaired,
                $"{setup.Advice} `{command}` {(succeeded ? "succeeded" : "failed")}: {RunText.Summarize(result)}")
            with { Node = scope.WorkspaceNode, FailureClass = succeeded ? "Repaired" : "RepairFailed", FailureSignature = succeeded ? setup.Cause : failed });
    }
}
