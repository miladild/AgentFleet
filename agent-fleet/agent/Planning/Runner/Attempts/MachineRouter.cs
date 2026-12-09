namespace AgentFleet;

/// <summary>What the choice of machines for one attempt starts from.</summary>
/// <param name="Plan">The plan the attempt belongs to.</param>
/// <param name="Step">The step the attempt works on.</param>
/// <param name="Attempt">The attempt's number.</param>
/// <param name="Tier">The tier the attempt was asked to run on.</param>
/// <param name="Conversation">The conversation the round belongs to.</param>
/// <param name="Continuing">Whether the round goes on from a failed check in the same conversation.</param>
/// <param name="LastFailure">The failure the previous attempt ended with, when there was one.</param>
/// <param name="WorkspaceOverride">The workspace machine the caller named, if any.</param>
/// <param name="ModelMachineOverride">The model machine the repair ladder chose, if any.</param>
internal sealed record MachineRouteInput(PlanRecord Plan, PlanStep Step, int Attempt, string Tier, RoundContext Conversation, bool Continuing,
    string? LastFailure, string? WorkspaceOverride, string? ModelMachineOverride);

/// <summary>What the choice of machines settled, for the attempt to take over.</summary>
/// <param name="Plan">The plan as the store holds it once the step is claimed.</param>
/// <param name="Step">The step as the store holds it once claimed.</param>
/// <param name="Machine">The workspace machine, or null when the step runs on the hub.</param>
/// <param name="RetryRoute">The note about a workspace that moved on a retry.</param>
/// <param name="ModelMachine">The machine the model runs on.</param>
/// <param name="Tier">The tier the attempt runs on (the heavy tier when a tests step's hub writer was declined).</param>
/// <param name="AttemptDetail">What the run log says about why the attempt starts.</param>
/// <param name="Early">The attempt's result when it ends here, else null.</param>
internal sealed record MachineRoute(PlanRecord Plan, PlanStep Step, string? Machine, string? RetryRoute, string? ModelMachine, string Tier,
    string AttemptDetail, ModelAttemptResult? Early);

/// <summary>
/// Claims the attempt's step and chooses the machines it runs on: the workspace machine, the model machine and, for a tests step,
/// its writer.
/// </summary>
internal sealed class MachineRouter
{
    // The machine a tests step's model runs on (null keeps the step's own), whether it runs on the heavy tier because the hub was
    // turned away, and what the run log says about the writer.
    private sealed record TestsWriterRoute(string? ModelMachine, bool HeavyTier, string Note);

    private readonly IPlanRunStore _store;
    private readonly PlanRunnerOptions _options;
    private readonly PlanRunnerServices _services;
    private readonly MachineAssignment _machines;
    private readonly InterruptedStepRecovery _recovery;

    /// <summary>Makes the router of an attempt from the collaborators the attempts share.</summary>
    public MachineRouter(PlanRunnerCore core, MachineAssignment machines, InterruptedStepRecovery recovery)
    {
        _store = core.Store;
        _options = core.Options;
        _services = core.Services;
        _machines = machines;
        _recovery = recovery;
    }

    /// <summary>Claims the step, picks the machines and routes a tests step's writer. The route carries the attempt's result when it ends here.</summary>
    public async Task<MachineRoute> ChooseAsync(MachineRouteInput input, CancellationToken cancellationToken)
    {
        (PlanRecord plan, PlanStep step) = ClaimAttemptStep(input);
        string tier = input.Tier;

        (string? machine, string? retryRoute) = await ChooseAttemptMachineAsync(input, plan, step, cancellationToken);

        if (_services.Workers is not null && machine is null)
        {
            (machine, ModelAttemptResult? unavailable) = await SelectWorkspaceMachineAsync(input, plan, step, cancellationToken);
            if (unavailable is not null) return new MachineRoute(plan, step, machine, retryRoute, null, tier, string.Empty, unavailable);
        }

        // An attempt the router ends on purpose before any model call is marked so, and the step is parked at once with its reason.
        // Only the router sets the mark: a result that waits for a machine or a workspace must not carry it, or the step would be
        // parked with no retry.
        if (_services.EndBeforeModelCall?.Invoke(step) is { } end)
        {
            return new MachineRoute(plan, step, machine, retryRoute, null, tier, string.Empty,
                new ModelAttemptResult(step.Id, string.Empty, end.Reason, ShouldVerify: false, Machine: machine, Session: input.Conversation.Session,
                    NoModelCall: end.NoModelCall));
        }

        string attemptDetail = AttemptStartDetail(input, retryRoute);
        string? fallbackHub = _services.Fleet?.Nodes.SingleOrDefault(node => node.Fallback)?.Name;

        // Climbing to the hub is the decision of the repair ladder (see StepRunner), passed in as the model machine.
        string? modelMachine = input.ModelMachineOverride ?? MachineAssignment.ModelMachineFor(_services.Mode?.Mode, step.Machine, machine, fallbackHub);
        if (_options.IsTestFirstTestsStep(step))
        {
            // A tests step's writer may be the hub, which the recovery scope or fleet mode can decline: another heavy-tier node then
            // writes the tests in the same worker workspace. With no such node the step's own model writes them, as it writes any
            // other step; the attempt is never ended without a model call, which would charge rounds no model worked.
            TestsWriterRoute writer = RouteTestsWriter(plan, step, fallbackHub);
            if (writer.ModelMachine is not null)
            {
                modelMachine = writer.ModelMachine;
            }

            if (writer.HeavyTier)
            {
                tier = FleetTiers.Heavy;
            }

            attemptDetail = $"{attemptDetail} {writer.Note}".TrimStart();
        }

        return new MachineRoute(plan, step, machine, retryRoute, modelMachine, tier, attemptDetail, null);
    }

    // Marks the step running in the store. Returns the plan and step as the store holds them now, or the ones this attempt holds when
    // the store has no record of the plan.
    private (PlanRecord Plan, PlanStep Step) ClaimAttemptStep(MachineRouteInput input)
    {
        DateTimeOffset startedUtc = DateTimeOffset.UtcNow;
        PlanRecord? claimed = _store.Update(input.Plan.Id, current => PlanRunTransitions.StartStepAttempt(current, input.Step.Id, input.Attempt, startedUtc));
        if (claimed is null)
        {
            return (input.Plan, input.Step);
        }

        return (claimed, claimed.Steps.Single(candidate => candidate.Id == input.Step.Id));
    }

    // The machine the worker workspace is staged on: the one named by the caller or the step, or on a retry a machine other than
    // the one that failed. A continuing conversation keeps the machine it has.
    private async Task<(string? Machine, string? RetryRoute)> ChooseAttemptMachineAsync(MachineRouteInput input, PlanRecord plan, PlanStep step,
        CancellationToken cancellationToken)
    {
        string? machine = input.WorkspaceOverride ?? step.Machine;
        string? retryRoute = null;
        if (machine is null && !input.Continuing && _recovery.HasPriorAttempt(plan.Id, step.Id))
        {
            (machine, retryRoute) = await _machines.SelectRetryMachineAsync(plan, step, input.Tier, cancellationToken);

            // "Could not move off this machine" is true of most retries (a fleet has one worker per tier) and means
            // nothing to the model; the note is for the log and the prompt only when the workspace really moved.
            if (machine is null)
            {
                retryRoute = null;
            }
        }

        return (machine, retryRoute);
    }

    // The attempt's workspace machine. Returns the failed attempt when no worker workspace is available, else null.
    private async Task<(string? Machine, ModelAttemptResult? Unavailable)> SelectWorkspaceMachineAsync(MachineRouteInput input, PlanRecord plan,
        PlanStep step, CancellationToken cancellationToken)
    {
        try
        {
            return (await _machines.SelectWorkspaceMachineAsync(plan, step, input.Tier, cancellationToken), null);
        }
        catch (InvalidOperationException exception) when (exception.Message.StartsWith("Worker workspace unavailable:", StringComparison.OrdinalIgnoreCase))
        {
            StepEventScope failed = StepEventScope.For(new StepAttempt(plan, step, input.Attempt, input.Tier), null, null, input.Conversation.Rung, input.Conversation.Round);
            _store.AddEvent(failed.PlanId, failed.Event(RunEventKind.AttemptStarted, exception.Message));
            return (null, new ModelAttemptResult(step.Id, string.Empty, exception.Message, ShouldVerify: false,
                WorkspaceFailure: exception.Message,
                ReroutableWorkspaceFailure: MachineAssignment.IsWorkerSelectionTemporarilyUnavailable(exception.Message),
                Session: input.Conversation.Session));
        }
    }

    // A tests step is written by the writer plan.testWriterNode chooses (FleetPlanConfig.DefaultTestWriter when it is not set):
    // "step" keeps the step's own model; a node name uses that node; "auto" uses the hub. The hub is turned away when recovery
    // scope or fleet mode does not allow it, and then the first heavy-tier node that is not the hub does the writing, or the
    // step's own model when there is none. The note says which writer was used and why, for the run log.
    private TestsWriterRoute RouteTestsWriter(PlanRecord plan, PlanStep step, string? fallbackHub)
    {
        TestWriterChoice choice = TestWriterChoice.Resolve(_services.TestWriterNode?.Invoke());
        string setting = $"test writer {choice.Describe()}";
        if (choice.Kind == TestWriterKind.Step)
        {
            return new TestsWriterRoute(null, false, $"The step's own model writes the tests ({setting}).");
        }

        string? writer = fallbackHub;
        string unknownNode = string.Empty;
        if (choice.Kind == TestWriterKind.Node)
        {
            bool known = _services.Fleet is null ||
                         _services.Fleet.Nodes.Any(node => !node.Vision && string.Equals(node.Name, choice.Node, StringComparison.OrdinalIgnoreCase));
            if (known)
            {
                writer = choice.Node;
            }
            else
            {
                unknownNode = $" The fleet has no node '{choice.Node}', so the automatic writer is used.";
            }
        }

        if (writer is null)
        {
            return new TestsWriterRoute(null, false, $"The step's own model writes the tests ({setting}; no hub is configured).{unknownNode}");
        }

        bool isHub = string.Equals(writer, fallbackHub, StringComparison.OrdinalIgnoreCase);
        if (!isHub || _services.AllowsHubRescue(plan, step))
        {
            return new TestsWriterRoute(writer, false, $"{writer} writes the tests ({setting}).{unknownNode}");
        }

        string? heavy = _services.Fleet?.Nodes.FirstOrDefault(node => !node.Fallback && !node.Vision && node.Tier == FleetTiers.Heavy)?.Name;
        return heavy is not null
            ? new TestsWriterRoute(heavy, true, $"{heavy} writes the tests ({setting}): the test writer hub is not allowed by recovery scope or fleet mode; " +
                                                $"using the heavy tier in the same worker workspace.{unknownNode}")
            : new TestsWriterRoute(null, false, $"The step's own model writes the tests ({setting}): the test writer hub is not allowed by recovery " +
                                                $"scope or fleet mode and no other heavy-tier node is configured.{unknownNode}");
    }

    // What the run log says about why this attempt or round starts.
    private static string AttemptStartDetail(MachineRouteInput input, string? retryRoute)
    {
        RoundContext conversation = input.Conversation;
        return input.Continuing
            ? $"Round {conversation.Round}: the output of the failed check goes back into the same conversation."
            : retryRoute ?? (string.IsNullOrWhiteSpace(input.LastFailure)
                ? string.Empty
                : input.Attempt > 1 ? "Retrying with the previous failure; the requested task tier is unchanged." : "Picking up after the stop, with the last failure.");
    }
}
