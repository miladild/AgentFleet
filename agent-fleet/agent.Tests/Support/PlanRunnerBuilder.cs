using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

// Builds a PlanRunner for a test. Each optional collaborator starts at the value the constructor uses when it is not
// given: the default attempt timeout and rung size, the real delays and clock, no workers and a null logger. A test sets
// only what it changes. The agent is required; the check results default to a command that passes.
internal sealed class PlanRunnerBuilder(FleetPlanStore store)
{
    private IStepAgent? _agent;
    private PlanTools? _tools;
    private Func<string, string> _checks = TestDoubles.Pass;
    private ILogger _logger = NullLogger.Instance;
    private IWorkerWorkspaceManager? _workers;
    private TimeSpan? _attemptTimeout;
    private Func<int, TimeSpan>? _transientDelay;
    private Func<TimeSpan, CancellationToken, Task>? _delayAsync;
    private FleetOptions? _fleetOptions;
    private FleetHealthMonitor? _healthMonitor;
    private PlanContextRecorder? _recorder;
    private FleetContextJournal? _journal;
    private ISleepGuard? _sleepGuard;
    private FleetModeService? _modeService;
    private Func<DateTimeOffset>? _utcNow;
    private int _roundsPerRung = RepairLadder.DefaultRoundsPerRung;
    private TimeSpan? _stepClock;
    private IPlanNotifier? _notifier;
    private bool _stepGuidance;
    private FitProbeService? _fitProbes;
    private FailFirstMode _failFirst = FailFirstMode.Off;
    private TestFirstMode _testFirst = TestFirstMode.Off;
    private Func<string?>? _testWriterNode;
    private EditCheckSettings? _editCheck;
    private HarnessOptions? _harness;

    public PlanRunnerBuilder WithAgent(IStepAgent agent)
    {
        _agent = agent;
        return this;
    }

    // Each check command gets the output this function gives for it. The validator says every diagram is valid.
    public PlanRunnerBuilder WithChecks(Func<string, string> checks)
    {
        _checks = checks;
        return this;
    }

    // Tools built by the test itself, used in place of the check results.
    public PlanRunnerBuilder WithTools(PlanTools tools)
    {
        _tools = tools;
        return this;
    }

    public PlanRunnerBuilder WithWorkers(IWorkerWorkspaceManager? workers)
    {
        _workers = workers;
        return this;
    }

    public PlanRunnerBuilder WithAttemptTimeout(TimeSpan? timeout)
    {
        _attemptTimeout = timeout;
        return this;
    }

    public PlanRunnerBuilder WithLogger(ILogger logger)
    {
        _logger = logger;
        return this;
    }

    // Retries and the waits between them run at once instead of in real time.
    public PlanRunnerBuilder WithoutDelays()
    {
        _transientDelay = _ => TimeSpan.Zero;
        _delayAsync = (_, _) => Task.CompletedTask;
        return this;
    }

    // The wait between machine retries. Set on its own when a test needs only this one of the two delays.
    public PlanRunnerBuilder WithTransientDelay(Func<int, TimeSpan>? transientDelay)
    {
        _transientDelay = transientDelay;
        return this;
    }

    // The wait itself, used for every delay the runner makes that goes through it.
    public PlanRunnerBuilder WithDelayAsync(Func<TimeSpan, CancellationToken, Task>? delayAsync)
    {
        _delayAsync = delayAsync;
        return this;
    }

    public PlanRunnerBuilder WithFleetOptions(FleetOptions? options)
    {
        _fleetOptions = options;
        return this;
    }

    public PlanRunnerBuilder WithHealthMonitor(FleetHealthMonitor? health)
    {
        _healthMonitor = health;
        return this;
    }

    public PlanRunnerBuilder WithRecorder(PlanContextRecorder? recorder)
    {
        _recorder = recorder;
        return this;
    }

    public PlanRunnerBuilder WithJournal(FleetContextJournal? journal)
    {
        _journal = journal;
        return this;
    }

    public PlanRunnerBuilder WithSleepGuard(ISleepGuard? sleepGuard)
    {
        _sleepGuard = sleepGuard;
        return this;
    }

    public PlanRunnerBuilder WithModeService(FleetModeService? modeService)
    {
        _modeService = modeService;
        return this;
    }

    public PlanRunnerBuilder WithUtcNow(Func<DateTimeOffset>? utcNow)
    {
        _utcNow = utcNow;
        return this;
    }

    public PlanRunnerBuilder WithRoundsPerRung(int roundsPerRung)
    {
        _roundsPerRung = roundsPerRung;
        return this;
    }

    public PlanRunnerBuilder WithStepClock(TimeSpan? stepClock)
    {
        _stepClock = stepClock;
        return this;
    }

    public PlanRunnerBuilder WithNotifier(IPlanNotifier? notifier)
    {
        _notifier = notifier;
        return this;
    }

    public PlanRunnerBuilder WithStepGuidance(bool stepGuidance)
    {
        _stepGuidance = stepGuidance;
        return this;
    }

    public PlanRunnerBuilder WithFitProbes(FitProbeService? fitProbes)
    {
        _fitProbes = fitProbes;
        return this;
    }

    public PlanRunnerBuilder WithFailFirst(FailFirstMode failFirst)
    {
        _failFirst = failFirst;
        return this;
    }

    public PlanRunnerBuilder WithTestFirst(TestFirstMode testFirst)
    {
        _testFirst = testFirst;
        return this;
    }

    public PlanRunnerBuilder WithTestWriterNode(Func<string?>? testWriterNode)
    {
        _testWriterNode = testWriterNode;
        return this;
    }

    public PlanRunnerBuilder WithEditCheck(EditCheckSettings? editCheck)
    {
        _editCheck = editCheck;
        return this;
    }

    public PlanRunnerBuilder WithHarness(HarnessOptions? harness)
    {
        _harness = harness;
        return this;
    }

    public PlanRunner Build()
    {
        IStepAgent agent = _agent ?? throw new InvalidOperationException("WithAgent must be called before Build.");
        PlanTools tools = _tools ?? new PlanTools(store, TestDoubles.Valid, (command, _, _) => Task.FromResult(_checks(command)));
        return new PlanRunner(store, tools, agent, _logger, _attemptTimeout,
            fleetOptions: _fleetOptions, healthMonitor: _healthMonitor, recorder: _recorder, journal: _journal,
            transientDelay: _transientDelay, sleepGuard: _sleepGuard, workerWorkspaces: _workers, modeService: _modeService,
            delayAsync: _delayAsync, utcNow: _utcNow, roundsPerRung: _roundsPerRung, stepClock: _stepClock,
            notifier: _notifier, stepGuidance: _stepGuidance, fitProbes: _fitProbes, failFirst: _failFirst,
            testFirst: _testFirst, testWriterNode: _testWriterNode, editCheck: _editCheck, harness: _harness);
    }
}
