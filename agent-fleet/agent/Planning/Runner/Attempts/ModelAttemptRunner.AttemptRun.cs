namespace AgentFleet;

/// <summary>
/// The state of one model attempt, and its phases in the order they run. The try / catch / finally is in ExecuteAsync. The work
/// and staging phases are in ModelAttemptRunner.AttemptRun.Work.cs, the model call and its ambient scopes in
/// ModelAttemptRunner.AttemptRun.Model.cs, the steps around the call in ModelAttemptRunner.Steps.cs, the outcomes in
/// ModelAttemptRunner.Outcome.cs and the publish of the work in ModelAttemptRunner.Publish.cs.
/// </summary>
internal sealed partial class ModelAttemptRunner
{
    /// <summary>What the attempts use beyond the plan runner's core. The attempt runner builds it once and hands it to every attempt.</summary>
    private sealed record AttemptCollaborators(
        PlanRunContexts Contexts,
        HubModeLog HubMode,
        StepStartingState StartingState,
        MachineAssignment Machines,
        FrozenTestKeeper FrozenTests,
        EnvironmentRepairer Environment,
        StuckStepLog StuckLog,
        StepAcceptance Acceptance,
        TypecheckAdvisor Typecheck,
        InterruptedStepRecovery Recovery);

    private sealed partial class AttemptRun
    {
        private readonly FleetPlanStore _store;
        private readonly PlanTools _tools;
        private readonly IStepAgent _agent;
        private readonly ILogger _logger;
        private readonly PlanRunnerOptions _options;
        private readonly PlanRunnerServices _services;
        private readonly PlanRunContexts _contexts;
        private readonly HubModeLog _hubMode;
        private readonly StepStartingState _startingState;
        private readonly MachineAssignment _machines;
        private readonly FrozenTestKeeper _frozenTests;
        private readonly EnvironmentRepairer _environment;
        private readonly StuckStepLog _stuckLog;
        private readonly StepAcceptance _acceptance;
        private readonly TypecheckAdvisor _typecheck;
        private readonly InterruptedStepRecovery _recovery;
        private readonly int _attempt;
        private readonly string? _lastFailure;
        private readonly bool _parallelGroup;
        private readonly CancellationToken _cancellationToken;
        private readonly string? _workspaceOverride;
        private readonly string? _modelMachineOverride;
        private readonly CallLimit? _limit;
        private readonly RoundContext _conversation;
        private readonly bool _continuing;

        private PlanRecord _plan;
        private PlanStep _step;
        private string _tier;
        private string? _machine;
        private string? _retryRoute;
        private string? _modelMachine;
        private string _attemptDetail = string.Empty;
        private StepEventScope _at;
        // Each of the five below is set by RecordStart or WatchTools, which RunAsync calls before any code reads it.
        private System.Diagnostics.Stopwatch _stopwatch = null!;
        private CancellationTokenSource _attemptCancellation = null!;
        private ModelAttemptResult _result = null!;
        private StepToolActivity _activity = null!;
        private ModelStallWatch _stall = null!;

        private PlanTools.WorkSnapshot? _work;
        private IWorkerWorkspaceSession? _worker;
        private bool _stagingWorkerWorkspace;
        private string _fileContext = string.Empty;
        private string? _contextId;
        private string _runId = string.Empty;
        private EditCheckGate? _editCheck;
        private bool _cancelledAttempt;

        public AttemptRun(PlanRunnerCore core, AttemptCollaborators collaborators, AttemptRequest request, CancellationToken cancellationToken)
        {
            _store = core.Store;
            _tools = core.Tools;
            _agent = core.Agent;
            _logger = core.Logger;
            _options = core.Options;
            _services = core.Services;
            _contexts = collaborators.Contexts;
            _hubMode = collaborators.HubMode;
            _startingState = collaborators.StartingState;
            _machines = collaborators.Machines;
            _frozenTests = collaborators.FrozenTests;
            _environment = collaborators.Environment;
            _stuckLog = collaborators.StuckLog;
            _acceptance = collaborators.Acceptance;
            _typecheck = collaborators.Typecheck;
            _recovery = collaborators.Recovery;
            _plan = request.Plan;
            _step = request.Step;
            _attempt = request.Attempt;
            _lastFailure = request.LastFailure;
            _tier = request.Tier;
            _parallelGroup = request.ParallelGroup;
            _cancellationToken = cancellationToken;
            _workspaceOverride = request.WorkspaceOverride;
            _modelMachineOverride = request.ModelMachineOverride;
            _limit = request.Limit;
            // A model call belongs to a conversation. The first attempt of a parallel group opens its own.
            _conversation = request.Round ?? new RoundContext(_agent.OpenSession(), RepairLadder.RequestedTierRung, 1);
            _continuing = _conversation.RepairMessage is not null;
        }

        // Runs the attempt: logs the start, chooses the machines, records the start and watches the tools, then runs the model work.
        public async Task<ModelAttemptResult> RunAsync()
        {
            LogStart();
            ModelAttemptResult? early = await ChooseMachinesAsync();
            if (early is not null) return early;

            RecordStart();
            try
            {
                _attemptCancellation.CancelAfter(_limit?.Duration ?? _options.AttemptTimeout);
                WatchTools();
                await ExecuteAsync();

                // A stalled round gives up its conversation: the call left behind must not be sent another message.
                return _result.Stalled ? _result : _result with { Session = _conversation.Session };
            }
            finally
            {
                _attemptCancellation.Dispose();
            }
        }

        // The run-log scope of this attempt's round, with the model's machine and the workspace's machine as given.
        private StepEventScope RoundScope(string? modelNode, string? workspaceNode) =>
            StepEventScope.For(new StepAttempt(_plan, _step, _attempt, _tier), modelNode, workspaceNode, _conversation.Rung, _conversation.Round);

        // Logs the attempt's start with its rung, round and tier.
        private void LogStart()
        {
            _logger.LogInformation(
                "Plan {PlanId} step {StepId} ({Title}): attempt {Attempt}, rung {Rung} round {Round} on the {Tier} tier{Parallel}.",
                _plan.Id,
                _step.Id,
                _step.Title,
                _attempt,
                _conversation.Rung,
                _conversation.Round,
                _tier,
                _parallelGroup ? " (parallel group)" : string.Empty);
        }

        // Claims the step, picks the machines and routes a tests step's writer. Returns the attempt's result when it ends here, else null.
        private async Task<ModelAttemptResult?> ChooseMachinesAsync()
        {
            (_plan, _step) = ClaimAttemptStep();

            (_machine, _retryRoute) = await ChooseAttemptMachineAsync();

            if (_services.Workers is not null && _machine is null)
            {
                ModelAttemptResult? unavailable = await SelectWorkspaceMachineAsync();
                if (unavailable is not null) return unavailable;
            }

            _attemptDetail = AttemptStartDetail();
            string? fallbackHub = _services.Fleet?.Nodes.SingleOrDefault(node => node.Fallback)?.Name;

            // Climbing to the hub is the decision of the repair ladder (see StepRunner), passed in as the model machine.
            _modelMachine = _modelMachineOverride ?? MachineAssignment.ModelMachineFor(_services.Mode?.Mode, _step.Machine, _machine, fallbackHub);
            return _options.IsTestFirstTestsStep(_step) ? RouteTestsWriterStep(fallbackHub) : null;
        }

        // The attempt's workspace machine. Returns the failed attempt when no worker workspace is available, else null.
        private async Task<ModelAttemptResult?> SelectWorkspaceMachineAsync()
        {
            try
            {
                _machine = await _machines.SelectWorkspaceMachineAsync(_plan, _step, _tier, _cancellationToken);
                return null;
            }
            catch (InvalidOperationException exception) when (exception.Message.StartsWith("Worker workspace unavailable:", StringComparison.OrdinalIgnoreCase))
            {
                StepEventScope failed = StepEventScope.For(new StepAttempt(_plan, _step, _attempt, _tier), null, null, _conversation.Rung, _conversation.Round);
                _store.AddEvent(failed.PlanId, failed.Event(RunEventKind.AttemptStarted, exception.Message));
                return new ModelAttemptResult(_step.Id, string.Empty, exception.Message, ShouldVerify: false,
                    WorkspaceFailure: exception.Message,
                    ReroutableWorkspaceFailure: MachineAssignment.IsWorkerSelectionTemporarilyUnavailable(exception.Message),
                    Session: _conversation.Session);
            }
        }

        // A tests step's writer may be the hub, which the recovery scope or fleet mode can decline: the heavy tier then writes the
        // tests in the same worker workspace. Returns the failed attempt when no heavy-tier writer is configured, else null.
        private ModelAttemptResult? RouteTestsWriterStep(string? fallbackHub)
        {
            TestsWriterRoute writer = RouteTestsWriter(fallbackHub);
            _modelMachine = writer.ModelMachine;
            if (!writer.HubDeclined)
            {
                return null;
            }

            _tier = FleetTiers.Heavy;
            _attemptDetail += " The test writer hub is not allowed by recovery scope or fleet mode; using the heavy tier in the same worker workspace.";
            return _modelMachine is null
                ? new ModelAttemptResult(_step.Id, string.Empty, "No non-hub heavy-tier test writer is configured.", ShouldVerify: false, Machine: _machine)
                : null;
        }

        // Logs a change of hub mode and the started event, and makes the attempt's clock and cancellation source.
        private void RecordStart()
        {
            _hubMode.BeforeAttempt(_plan.Id, _step.Id, _attempt);
            _at = StepEventScope.For(new StepAttempt(_plan, _step, _attempt, _tier), _modelMachine, _machine, _conversation.Rung, _conversation.Round);
            _store.AddEvent(_at.PlanId, _at.Event(RunEventKind.AttemptStarted, _attemptDetail) with { Node = _modelMachine });

            _stopwatch = System.Diagnostics.Stopwatch.StartNew();
            _result = new(_step.Id, string.Empty, null, ShouldVerify: false, Machine: _machine, ModelNode: _modelMachine);
            _attemptCancellation = CancellationTokenSource.CreateLinkedTokenSource(_cancellationToken);
        }

        // Watches the model's tool calls: each one is progress for the stall watch, a changing one is logged, and the stuck guard sees test commands.
        private void WatchTools()
        {
            // A round that goes on from a failed check, or a fresh conversation with a brief, is a repair round (see StepToolActivity.RepairRound).
            _activity = new StepToolActivity { RepairRound = _conversation.RepairMessage is not null || !string.IsNullOrEmpty(_conversation.Brief) };
            _stall = new ModelStallWatch(_options.StallLimit, _options.StallGrace);
            _activity.Observed = (toolName, command) =>
            {
                _stall.Progress();
                // Only a worker round is reconciled after a restart, so only a worker round's changing calls go to the run log.
                if (_worker is not null && !ReadOnlyTools.Contains(toolName))
                {
                    _store.AddEvent(_at.PlanId, _at.Event(ToolCallLogKinds.ChangingToolEvent, command is null ? toolName : $"{toolName}: {command}") with { Node = _machine });
                }
            };
            if (_options.Harness.StuckGuardEnabled)
            {
                _activity.StuckGuard = (family, outcome, output) => _stuckLog.Observe(
                    StepEventScope.For(new StepAttempt(_plan, _step, _attempt, _tier), _modelMachine, _machine, _conversation.Rung, _conversation.Round),
                    family, outcome, output, "a test command the model ran");
            }
        }

        // The model work with its catch blocks: a failure becomes the attempt's result, and a stopped run is rethrown after the finally.
        private async Task ExecuteAsync()
        {
            try
            {
                await PrepareWorkspaceAsync();
                PrepareAttemptContext();
                await CallModelAsync();
            }
            catch (OperationCanceledException) when (!_cancellationToken.IsCancellationRequested)
            {
                _result = TimedOutAttempt(_attemptCancellation.IsCancellationRequested);
            }
            catch (OperationCanceledException) when (_cancellationToken.IsCancellationRequested)
            {
                // The run was stopped: this attempt throws and returns nothing, so the session is disposed in the finally below.
                _cancelledAttempt = true;
                throw;
            }
            catch (ModelStalledException stalled)
            {
                _result = StalledAttempt(stalled);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _result = FailedAttempt(exception);
            }
            finally
            {
                await FinishAttemptAsync();
            }
        }

        // Ends the attempt however it ended: the edit check, then the publish of its work, then the worker when the run was stopped.
        private async Task FinishAttemptAsync()
        {
            // The edit check ends with the attempt however it ended (a timeout or a failure too), and before the sync below sends
            // the worker's files to the hub: a run left worse than its best state goes back to that state first.
            if (_editCheck is not null)
            {
                await FinishEditCheckAsync();
                _editCheck = null;
            }

            try
            {
                _result = await PublishAttemptWorkAsync(_result);
            }
            finally
            {
                // Publishing needs the session, so it is disposed only after it; a stopped attempt gives no result to dispose it.
                if (_cancelledAttempt) _worker?.Dispose();
            }
        }
    }
}
