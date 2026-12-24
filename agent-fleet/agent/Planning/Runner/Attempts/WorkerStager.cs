namespace AgentFleet;

/// <summary>What the staging of one attempt's workspace needs to know about the attempt, as it stands after the machines are chosen.</summary>
/// <param name="Plan">The plan the attempt belongs to, as the store holds it.</param>
/// <param name="Step">The step the attempt works on.</param>
/// <param name="Attempt">The attempt's number.</param>
/// <param name="Tier">The tier the attempt runs on.</param>
/// <param name="Machine">The machine of the workspace.</param>
/// <param name="ModelMachine">The machine the model runs on.</param>
/// <param name="Conversation">The conversation the round belongs to.</param>
/// <param name="Continuing">Whether the round goes on from a failed check in the same conversation.</param>
/// <param name="LastFailure">The failure the previous attempt ended with, when there was one.</param>
internal sealed record WorkerStageInput(PlanRecord Plan, PlanStep Step, int Attempt, string Tier, string? Machine, string? ModelMachine,
    RoundContext Conversation, bool Continuing, string? LastFailure);

/// <summary>
/// The workspace of one model attempt: the snapshot of the work, the file context, the staged worker copy and the edit check. The
/// state is kept here, and set step by step, because the attempt's catch blocks read what had been set when a step failed.
/// </summary>
internal sealed class WorkerStager
{
    private readonly IWorkerRunStore _store;
    private readonly PlanWorkSnapshots _snapshots;
    private readonly PlanRunnerServices _services;
    private readonly StepStartingState _startingState;
    private readonly FrozenTestKeeper _frozenTests;
    private readonly EnvironmentRepairer _environment;
    private readonly StepAcceptance _acceptance;
    private readonly EditCheckSetup _editChecks;

    /// <summary>Makes the stager of an attempt from the collaborators the attempts share.</summary>
    public WorkerStager(PlanRunnerCore core, StepStartingState startingState, FrozenTestKeeper frozenTests, EnvironmentRepairer environment,
        StepAcceptance acceptance, StepBaselines baselines)
    {
        _store = core.Store;
        _snapshots = core.Tools.Snapshots;
        _services = core.Services;
        _startingState = startingState;
        _frozenTests = frozenTests;
        _environment = environment;
        _acceptance = acceptance;
        _editChecks = new EditCheckSetup(core.Tools.Commands, core.Logger, core.Options, baselines);
    }

    /// <summary>The snapshot of the work taken before the attempt, or null before it is taken.</summary>
    public WorkSnapshot? Work { get; private set; }

    /// <summary>The staged worker workspace, or null when the step runs on the hub or staging has not finished.</summary>
    public IWorkerWorkspaceSession? Worker { get; private set; }

    /// <summary>Whether the worker workspace is being staged right now (a failure then is a workspace failure).</summary>
    public bool Staging { get; private set; }

    /// <summary>The step's file text for the first message of a conversation, or empty.</summary>
    public string FileContext { get; private set; } = string.Empty;

    /// <summary>The edit check of the attempt, or null when none was made or it has finished.</summary>
    public EditCheckGate? EditCheck { get; set; }

    /// <summary>Snapshots the work, records the starting state, loads the file context, and stages the worker copy when there are workers.</summary>
    public async Task PrepareAsync(WorkerStageInput input, CancellationToken cancellationToken)
    {
        (PlanRecord plan, PlanStep step, int attempt, string tier) = (input.Plan, input.Step, input.Attempt, input.Tier);
        Work = await _snapshots.SnapshotWorkAsync(plan, cancellationToken);
        // The starting state is recorded before the model is called and before the worker copy is staged (which heals the hub).
        _startingState.RecordStartingState(new StepAttempt(plan, step, attempt, tier),
            new AttemptPlacement(input.Machine, input.ModelMachine, input.Conversation.Rung, input.Conversation.Round), Work);
        FileContext = await LoadFileContextAsync(input, cancellationToken);

        // The worker is staged here, inside the try: the catch blocks read the flag and the worker this block sets.
        if (_services.Workers is not null)
        {
            if (string.IsNullOrWhiteSpace(input.Machine))
            {
                throw new InvalidOperationException($"Worker workspace unavailable: no ready worker can serve the requested {tier} tier.");
            }

            string machine = input.Machine;
            Staging = true;
            _frozenTests.HealFrozenHubCopies(plan);
            Worker = await _services.Workers.StageAsync(plan.ToWorkerScope(step), machine, cancellationToken);
            Staging = false;
            SaveStagedBaseline(plan, step, attempt, machine, Worker);
            _store.AddEvent(plan.Id,
                RunEvents.ForStep(step.Id, attempt, tier, RunEventKind.WorkspaceStaged, "Staged the project on this worker. File tools and this step's verification command run in that worker workspace.")
                    with { Node = machine, ModelNode = input.ModelMachine, WorkspaceNode = machine });
            // The mark says this round's changing tool calls are logged from here on (see RoundMadeNoChangingCall).
            _store.AddEvent(plan.Id,
                RunEvents.ForStep(step.Id, attempt, tier, ToolCallLogKinds.ToolLoggedEvent, "Tool calls of this round are logged from here on, so a restart can tell whether the round changed anything.")
                    with { Node = machine, ModelNode = input.ModelMachine, WorkspaceNode = machine });
            await _environment.PrepareWorkerDependenciesAsync(plan,
                StepEventScope.For(new StepAttempt(plan, step, attempt, tier), input.ModelMachine, machine, input.Conversation.Rung, input.Conversation.Round),
                Worker, cancellationToken);
            EditCheck = _editChecks.Create(plan, step, Worker, _acceptance.UntouchedListedFilesAtStart(plan, step, Work));
        }
    }

    // The files of the step go into the first message of a conversation. A follow-up message needs none, and neither does a brief
    // that already has the packet in it. A retry on a small window gets none either: its first message is never shortened, and the
    // files it reads can be.
    private async Task<string> LoadFileContextAsync(WorkerStageInput input, CancellationToken cancellationToken)
    {
        int? answerWindow = _services.ContextWindowOf(input.ModelMachine ?? input.Machine, input.Tier);
        return input.Continuing || input.Conversation.BriefIsPacket || input.LastFailure is not null && PlanRunnerServices.SmallWindow(answerWindow)
            ? string.Empty
            : await StepFileContext.LoadAsync(input.Plan, input.Step,
                MachineProfile.StepFileCharacterBudget(answerWindow, StepFileContext.MaxStepContextCharacters),
                cancellationToken);
    }

    // The staged files are the baseline a restart compares against, so a baseline that cannot be saved means the worker is not usable.
    private void SaveStagedBaseline(PlanRecord plan, PlanStep step, int attempt, string machine, IWorkerWorkspaceSession worker)
    {
        try
        {
            _store.SaveWorkerBaseline(plan.Id, step.Id, attempt, machine, worker.BaselineHashes());
        }
        catch (Exception exception) when (FileErrors.IsExpected(exception))
        {
            throw new InvalidOperationException("Worker workspace unavailable: could not save the staged file baseline for restart recovery.", exception);
        }
    }

    /// <summary>Returns the summary for the attempt's event, or null when no gate was made. Called once per attempt (the gate is cleared).</summary>
    public Task<string?> FinishEditCheckAsync(PlanRecord plan, PlanStep step, int attempt) => _editChecks.FinishAsync(EditCheck, plan, step, attempt);
}
