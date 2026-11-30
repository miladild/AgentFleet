namespace AgentFleet;

// Repairs what the machine lacks for the project's checks: the environment doctor's install after a failed check, and the
// project's dependencies on a worker's fresh copy.
internal sealed class EnvironmentRepairer
{
    private readonly FleetPlanStore _store;
    private readonly PlanTools _tools;
    private readonly PlanRunnerOptions _options;

    public EnvironmentRepairer(FleetPlanStore store, PlanTools tools, PlanRunnerOptions options)
    {
        _store = store;
        _tools = tools;
        _options = options;
    }

    /// <summary>
    /// The environment doctor's turn: a failure that is a project dependency the machine lacks gets the project's own
    /// install, once per cause and step, and the check runs again without costing a round. Returns whether to run the
    /// check again, and a note for the model and the log when the fleet could not repair it.
    /// </summary>
    internal async Task<(bool Rerun, string? Note)> TryRepairEnvironmentAsync(
        PlanRecord plan, PlanStep step, int attempt, string tier, int rung, int round, ModelAttemptResult model, string output, CancellationToken cancellationToken)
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
            StepEventScope refusedAt = StepEventScope.For(plan, step, attempt, tier, null, model.Machine, rung, round);
            _store.AddEvent(refusedAt.PlanId, refusedAt.Event(RunEventKind.EnvironmentRepaired, $"The fleet does not repair this by itself. {repair.Advice}")
                with { FailureClass = "NotRepaired", FailureSignature = repair.Cause });
            return (false, $"Fleet note: {repair.Advice}");
        }

        (bool succeeded, string result) = await _tools.RunRepairCommandAsync(plan, repair.Command, cancellationToken);
        StepEventScope repairAt = StepEventScope.For(plan, step, attempt, tier, null, model.Machine, rung, round);
        _store.AddEvent(repairAt.PlanId, repairAt.Event(RunEventKind.EnvironmentRepaired,
                $"{repair.Advice} `{repair.Command}` {(succeeded ? "succeeded" : "failed")}: {RunText.Summarize(result)}")
            with { FailureClass = succeeded ? "Repaired" : "RepairFailed", FailureSignature = repair.Cause });
        return succeeded
            ? (true, null)
            : (false, $"Fleet note: `{repair.Command}` was run to install what the project declares and failed: {RunText.Summarize(result)}");
    }

    // A fresh worker copy has no installed packages: the model's first test run then fails on a missing package and the model
    // installs things itself (measured: it added a package the project never asked for). Done once for each plan and machine,
    // whose copy of the project stays between rounds. A failure is only recorded: the check's own failure is repaired as before.
    internal async Task PrepareWorkerDependenciesAsync(
        PlanRecord plan, PlanStep step, int attempt, string tier, int rung, int round, string machine, string? modelMachine,
        IWorkerWorkspaceSession worker, CancellationToken cancellationToken)
    {
        const string failed = "node-modules-setup";
        if (!_options.Harness.EnablePrepareDependencies || EnvironmentDoctor.Setup(plan.WorkingDirectory) is not { Command: { } command } setup ||
            (_store.Get(plan.Id)?.Events ?? []).Any(runEvent => runEvent.Kind == RunEventKind.EnvironmentRepaired &&
                string.Equals(runEvent.WorkspaceNode, machine, StringComparison.OrdinalIgnoreCase) &&
                (runEvent.FailureSignature == setup.Cause || runEvent.FailureSignature == failed)))
        {
            return;
        }

        bool succeeded;
        string result;
        using (worker.Enter())
        {
            (succeeded, result) = await _tools.RunRepairCommandAsync(plan, command, cancellationToken);
        }

        StepEventScope setupAt = StepEventScope.For(plan, step, attempt, tier, modelMachine, machine, rung, round);
        _store.AddEvent(setupAt.PlanId, setupAt.Event(RunEventKind.EnvironmentRepaired,
                $"{setup.Advice} `{command}` {(succeeded ? "succeeded" : "failed")}: {RunText.Summarize(result)}")
            with { Node = machine, FailureClass = succeeded ? "Repaired" : "RepairFailed", FailureSignature = succeeded ? setup.Cause : failed });
    }
}
