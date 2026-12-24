namespace AgentFleet;

/// <summary>
/// The state of one model attempt, and its phases in the order they run. The try / catch / finally is in ExecuteAsync. The work
/// and staging phases are in ModelAttemptRunner.AttemptRun.Work.cs, the model call and its ambient scopes in
/// ModelAttemptRunner.AttemptRun.Model.cs, the steps around the call in ModelAttemptRunner.Steps.cs, the outcomes in
/// ModelAttemptRunner.Outcome.cs and the publish of the work in ModelAttemptRunner.Publish.cs.
/// </summary>
internal sealed partial class ModelAttemptRunner
{
    private sealed partial class AttemptRun
    {
        private readonly IWorkerRunStore _store;
        private readonly IStepAgent _agent;
        private readonly ILogger _logger;
        private readonly PlanRunnerOptions _options;
        private readonly PlanRunnerServices _services;
        private readonly AttemptCollaborators _collaborators;
        private readonly int _attempt;
        private readonly string? _lastFailure;
        private readonly bool _parallelGroup;
        private readonly CancellationToken _cancellationToken;
        private readonly string? _workspaceOverride;
        private readonly string? _modelMachineOverride;
        // The step's or the run's time left, as the step gave it; the attempt stops the call at it only when it is shorter than its own limit.
        private readonly CallLimit? _stepLimit;
        private readonly RunLimits _limits;
        private readonly RoundContext _conversation;
        private readonly bool _continuing;
        private readonly AttemptPrompt _prompt;
        private readonly WorkPublisher _publisher;
        private readonly WorkerStager _stage;
        private readonly MachineRouter _router;
        private readonly ToolWatch _toolWatch;

        private PlanRecord _plan;
        private PlanStep _step;
        private string _tier;
        private string? _machine;
        private string? _retryRoute;
        private string? _modelMachine;
        private string _attemptDetail = string.Empty;
        // Both set by RecordStart, once the machine is known: the attempt's own time limit, and the step's limit when that is shorter.
        private AttemptTimeLimit _attemptTime = null!;
        private CallLimit? _limit;
        private StepEventScope _at;
        // Each of the five below is set by RecordStart or WatchTools, which RunAsync calls before any code reads it.
        private System.Diagnostics.Stopwatch _stopwatch = null!;
        private CancellationTokenSource _attemptCancellation = null!;
        private ModelAttemptResult _result = null!;
        private StepToolActivity _activity = null!;
        private ModelStallWatch _stall = null!;

        private string? _contextId;
        private string _runId = string.Empty;
        private bool _cancelledAttempt;

        public AttemptRun(PlanRunnerCore core, AttemptCollaborators collaborators, AttemptRequest request, CancellationToken cancellationToken)
        {
            _store = core.Store;
            _agent = core.Agent;
            _logger = core.Logger;
            _options = core.Options;
            _services = core.Services;
            _collaborators = collaborators;
            _plan = request.Plan;
            _step = request.Step;
            _attempt = request.Attempt;
            _lastFailure = request.LastFailure;
            _tier = request.Tier;
            _parallelGroup = request.ParallelGroup;
            _cancellationToken = cancellationToken;
            _workspaceOverride = request.WorkspaceOverride;
            _modelMachineOverride = request.ModelMachineOverride;
            _stepLimit = request.Limit;
            _limits = core.Limits;
            // A model call belongs to a conversation. The first attempt of a parallel group opens its own.
            _conversation = request.Round ?? new RoundContext(_agent.OpenSession(), RepairLadder.RequestedTierRung, 1);
            _continuing = _conversation.RepairMessage is not null;
            _prompt = new AttemptPrompt(_logger, _options);
            _stage = new WorkerStager(core, collaborators.StartingState, collaborators.FrozenTests, collaborators.Environment,
                collaborators.Acceptance, collaborators.Baselines);
            _router = new MachineRouter(core, collaborators.Machines, collaborators.Recovery);
            _toolWatch = new ToolWatch(_store, _options, collaborators.StuckLog);
            _publisher = new WorkPublisher(_store, core.Tools.Snapshots, _logger, _collaborators.Machines, _collaborators.Acceptance);
        }

        // Runs the attempt: logs the start, chooses the machines, records the start and watches the tools, then runs the model work.
        public async Task<ModelAttemptResult> RunAsync()
        {
            LogStart();
            ModelAttemptResult? early = await ChooseMachinesAsync();
            // The router marks an early result that ended before any model call (NoModelCall); this passes it on as it is.
            if (early is not null) return early;

            RecordStart();
            try
            {
                _attemptCancellation.CancelAfter(_limit?.Duration ?? _attemptTime.Duration);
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
            MachineRoute route = await _router.ChooseAsync(
                new MachineRouteInput(_plan, _step, _attempt, _tier, _conversation, _continuing, _lastFailure, _workspaceOverride, _modelMachineOverride),
                _cancellationToken);
            (_plan, _step, _machine, _retryRoute, _modelMachine, _tier, _attemptDetail) =
                (route.Plan, route.Step, route.Machine, route.RetryRoute, route.ModelMachine, route.Tier, route.AttemptDetail);
            return route.Early;
        }

        // Logs a change of hub mode and the started event, and makes the attempt's clock and cancellation source.
        private void RecordStart()
        {
            _collaborators.HubMode.BeforeAttempt(_plan.Id, _step.Id, _attempt);
            // The time limit is the machine's own when the machine that runs the model sets one, else the run's fleet-wide one.
            _attemptTime = _limits.AttemptLimitFor(_modelMachine ?? _machine);
            _limit = _stepLimit is { } stepLimit && stepLimit.Duration < _attemptTime.Duration ? stepLimit : null;
            _at = StepEventScope.For(new StepAttempt(_plan, _step, _attempt, _tier), _modelMachine, _machine, _conversation.Rung, _conversation.Round);
            string detail = string.IsNullOrEmpty(_attemptDetail) ? _attemptTime.Describe() : $"{_attemptDetail} {_attemptTime.Describe()}";
            _store.AddEvent(_at.PlanId, _at.Event(RunEventKind.AttemptStarted, detail) with { Node = _modelMachine });

            _stopwatch = System.Diagnostics.Stopwatch.StartNew();
            _result = new(_step.Id, string.Empty, null, ShouldVerify: false, Machine: _machine, ModelNode: _modelMachine);
            _attemptCancellation = CancellationTokenSource.CreateLinkedTokenSource(_cancellationToken);
        }

        // Watches the model's tool calls: each one is progress for the stall watch, a changing one is logged, the stuck guard sees test
        // commands, and the edit-loop watch sees them too, except in a test-first tests step.
        private void WatchTools() =>
            (_activity, _stall) = _toolWatch.Start(_conversation, _at, _machine, () => _stage.Worker is not null, _options.IsTestFirstTestsStep(_step));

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
            if (_stage.EditCheck is not null)
            {
                await FinishEditCheckAsync();
                _stage.EditCheck = null;
            }

            try
            {
                _result = await PublishAttemptWorkAsync(_result);
            }
            finally
            {
                // Publishing needs the session, so it is disposed only after it; a stopped attempt gives no result to dispose it.
                if (_cancelledAttempt) _stage.Worker?.Dispose();
            }
        }
    }
}
