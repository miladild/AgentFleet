using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

// Builds a PlanRunner for a test. Each setting starts at the value the runner uses when it is not given: the default
// options, no services and the real clock. A With method given null sets that setting back to its default. A test sets
// only what it changes. The agent is required; the check results default to a command that passes.
internal sealed class PlanRunnerBuilder(FleetPlanStore store)
{
    private static readonly PlanRunnerClock DefaultClock = new();

    private IStepAgent? _agent;
    private PlanTools? _tools;
    private Func<string, string> _checks = TestDoubles.Pass;
    private bool _gitAwareChecks;
    private ILogger _logger = NullLogger.Instance;
    private PlanRunnerOptions _options = new();
    private PlanRunnerServices _services = new();
    private PlanRunnerClock _clock = new();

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

    /// <summary>
    /// Like <see cref="WithChecks"/>, but git commands run for real in the project folder, so the runner's git probes read the
    /// real repository. Every other command gets the output the given function gives for it.
    /// </summary>
    /// <param name="checks">Answers each command that is not a git command.</param>
    /// <returns>This builder, for chaining.</returns>
    public PlanRunnerBuilder WithGitAwareChecks(Func<string, string> checks)
    {
        _checks = checks;
        _gitAwareChecks = true;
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
        _services = _services with { Workers = workers };
        return this;
    }

    /// <summary>
    /// Sets the fleet options, the health monitor and the worker workspace manager that a worker step runs with, in one call.
    /// </summary>
    /// <param name="options">The fleet options, or null for the runner's default.</param>
    /// <param name="health">The health monitor, or null for none.</param>
    /// <param name="workspaces">The worker workspace manager, or null for none.</param>
    /// <returns>This builder, for chaining.</returns>
    public PlanRunnerBuilder OnWorker(FleetOptions? options, FleetHealthMonitor? health, IWorkerWorkspaceManager? workspaces) =>
        WithFleetOptions(options).WithHealthMonitor(health).WithWorkers(workspaces);

    public PlanRunnerBuilder WithAttemptTimeout(TimeSpan? timeout)
    {
        _options = _options with { AttemptTimeout = timeout ?? PlanRunnerOptions.DefaultAttemptTimeout };
        return this;
    }

    public PlanRunnerBuilder WithStallLimit(TimeSpan? stallLimit)
    {
        _options = _options with { StallLimit = stallLimit ?? PlanRunnerOptions.DefaultStallLimit };
        return this;
    }

    public PlanRunnerBuilder WithStallGrace(TimeSpan? stallGrace)
    {
        _options = _options with { StallGrace = stallGrace ?? PlanRunnerOptions.DefaultStallGrace };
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
        _clock = _clock with { TransientDelay = _ => TimeSpan.Zero, DelayAsync = (_, _) => Task.CompletedTask };
        return this;
    }

    // The wait between machine retries. Set on its own when a test needs only this one of the two delays.
    public PlanRunnerBuilder WithTransientDelay(Func<int, TimeSpan>? transientDelay)
    {
        _clock = _clock with { TransientDelay = transientDelay ?? DefaultClock.TransientDelay };
        return this;
    }

    // The wait itself, used for every delay the runner makes that goes through it.
    public PlanRunnerBuilder WithDelayAsync(Func<TimeSpan, CancellationToken, Task>? delayAsync)
    {
        _clock = _clock with { DelayAsync = delayAsync ?? DefaultClock.DelayAsync };
        return this;
    }

    public PlanRunnerBuilder WithFleetOptions(FleetOptions? options)
    {
        _services = _services with { Fleet = options };
        return this;
    }

    public PlanRunnerBuilder WithHealthMonitor(FleetHealthMonitor? health)
    {
        _services = _services with { Health = health };
        return this;
    }

    public PlanRunnerBuilder WithRecorder(PlanContextRecorder? recorder)
    {
        _services = _services with { Recorder = recorder };
        return this;
    }

    public PlanRunnerBuilder WithJournal(FleetContextJournal? journal)
    {
        _services = _services with { Journal = journal };
        return this;
    }

    public PlanRunnerBuilder WithSleepGuard(ISleepGuard? sleepGuard)
    {
        _services = _services with { SleepGuard = sleepGuard ?? NoSleepGuard.Instance };
        return this;
    }

    public PlanRunnerBuilder WithModeService(FleetModeService? modeService)
    {
        _services = _services with { Mode = modeService };
        return this;
    }

    public PlanRunnerBuilder WithUtcNow(Func<DateTimeOffset>? utcNow)
    {
        _clock = _clock with { UtcNow = utcNow ?? DefaultClock.UtcNow };
        return this;
    }

    public PlanRunnerBuilder WithRoundsPerRung(int roundsPerRung)
    {
        _options = _options with { RoundsPerRung = roundsPerRung };
        return this;
    }

    public PlanRunnerBuilder WithStepClock(TimeSpan? stepClock)
    {
        _options = _options with { StepClock = stepClock ?? PlanRunnerOptions.DefaultStepClock };
        return this;
    }

    // The fleet-wide limits a run reads when it starts, and each machine's own attempt time, as the host gives them from the config.
    public PlanRunnerBuilder WithLimits(Func<PlanLimits>? limits, Func<string, int?>? machineAttemptMinutes = null)
    {
        _services = _services with { Limits = limits, MachineAttemptMinutes = machineAttemptMinutes };
        return this;
    }

    public PlanRunnerBuilder WithNotifier(IPlanNotifier? notifier)
    {
        _services = _services with { Notifier = notifier };
        return this;
    }

    public PlanRunnerBuilder WithFitProbes(FitProbeService? fitProbes)
    {
        _services = _services with { CancelFitProbes = fitProbes is null ? null : reason => fitProbes.CancelAll(reason) };
        return this;
    }

    public PlanRunnerBuilder WithFailFirst(FailFirstMode failFirst)
    {
        _options = _options with { FailFirst = failFirst };
        return this;
    }

    public PlanRunnerBuilder WithTestFirst(TestFirstMode testFirst)
    {
        _options = _options with { TestFirst = testFirst };
        return this;
    }

    public PlanRunnerBuilder WithTestWriterNode(Func<string?>? testWriterNode)
    {
        _services = _services with { TestWriterNode = testWriterNode };
        return this;
    }

    public PlanRunnerBuilder WithHeavyStepsOnHub(bool on = true)
    {
        _services = _services with { HeavyStepsOnHub = () => on };
        return this;
    }

    // Ends every attempt whose step this function gives a reason for before any model is called, as a route that reaches no model
    // would. With marked false the router leaves the result unmarked, as a result that only waits for a machine is.
    public PlanRunnerBuilder WithEndBeforeModelCall(Func<PlanStep, string?>? reason, bool marked = true)
    {
        _services = _services with
        {
            EndBeforeModelCall = reason is null ? null : step => reason(step) is { } text ? new EarlyAttemptEnd(text, marked) : null
        };
        return this;
    }

    public PlanRunnerBuilder WithEditCheck(EditCheckSettings? editCheck)
    {
        _options = _options with { EditCheck = editCheck ?? new EditCheckSettings() };
        return this;
    }

    public PlanRunnerBuilder WithHarness(HarnessOptions? harness)
    {
        _options = _options with { Harness = harness ?? new HarnessOptions() };
        return this;
    }

    public PlanRunner Build()
    {
        IStepAgent agent = _agent ?? throw new InvalidOperationException("WithAgent must be called before Build.");
        PlanTools tools = _tools ?? new PlanTools(store, TestDoubles.Valid, RunCheckAsync);
        return new PlanRunner(store, tools, agent, _logger, new PlanRunnerSetup(_options, _services, _clock));
    }

    // Answers a check command with the configured function, or runs a git command for real when git-aware checks are on.
    private Task<string> RunCheckAsync(string command, string? directory, CancellationToken cancellationToken) =>
        _gitAwareChecks && command.StartsWith("git ", StringComparison.Ordinal)
            ? TestGit.RunShellAsync(command, directory, cancellationToken)
            : Task.FromResult(_checks(command));
}
