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

    public PlanRunnerBuilder WithWorkers(IWorkerWorkspaceManager workers)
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

    public PlanRunner Build()
    {
        IStepAgent agent = _agent ?? throw new InvalidOperationException("WithAgent must be called before Build.");
        PlanTools tools = _tools ?? new PlanTools(store, TestDoubles.Valid, (command, _, _) => Task.FromResult(_checks(command)));
        return new PlanRunner(store, tools, agent, _logger, _attemptTimeout,
            transientDelay: _transientDelay, delayAsync: _delayAsync, workerWorkspaces: _workers);
    }
}
