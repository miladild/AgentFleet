namespace AgentFleet;

// Steps of one parallel group: whether they can run side by side, and running them. The pure rules are in Domain/ParallelGroupRules.cs,
// the checks that read the project folder and the fleet settings are in ParallelGroupEnvironment.cs, and the run of one group is in
// ParallelGroupRunner.Run.cs.
internal sealed partial class ParallelGroupRunner
{
    private readonly FleetPlanStore _store;
    private readonly PlanTools _tools;
    private readonly PlanRunnerOptions _options;
    private readonly PlanRunnerServices _services;
    private readonly PlanRunnerClock _clock;
    private readonly StepRunner _stepRunner;
    private readonly ModelAttemptRunner _modelAttempts;
    private readonly StepStartingState _startingState;
    private readonly MachineAssignment _machines;
    private readonly RoundRecorder _rounds;
    private readonly CheckHealer _healer;
    private readonly StepParking _parking;
    private readonly PlanRunContexts _contexts;
    private readonly StepBaselines _baselines;
    private readonly ChangedFilesLog _changedFiles;

    /// <summary>
    /// The parallel-group runner. <paramref name="core"/> holds the store, the tools, the settings, the optional services and the
    /// clock; the other parts are the ones a group's steps run through. The plan runner builds one and asks it to try each group.
    /// </summary>
    public ParallelGroupRunner(PlanRunnerCore core, StepRunner stepRunner, ModelAttemptRunner modelAttempts,
        StepStartingState startingState, MachineAssignment machines, RoundRecorder rounds, CheckHealer healer, StepParking parking,
        PlanRunContexts contexts, StepBaselines baselines, ChangedFilesLog changedFiles)
    {
        _store = core.Store;
        _tools = core.Tools;
        _options = core.Options;
        _services = core.Services;
        _clock = core.Clock;
        _stepRunner = stepRunner;
        _modelAttempts = modelAttempts;
        _startingState = startingState;
        _machines = machines;
        _rounds = rounds;
        _healer = healer;
        _parking = parking;
        _contexts = contexts;
        _baselines = baselines;
        _changedFiles = changedFiles;
    }

    private async Task<string?> ParallelFallbackReasonAsync(PlanRecord plan, IReadOnlyList<PlanStep> steps, CancellationToken cancellationToken)
    {
        if (steps.Any(_options.IsTestFirstTestsStep)) return "tests steps need an isolated step-start change baseline";
        if (_services.Workers is not null)
        {
            return "worker workspaces sync each completed step to the shared project before the next one starts";
        }

        if (_services.Fleet is null || _services.Health is null)
        {
            return "fleet routing health is unavailable";
        }

        if (!ParallelGroupRules.HasDistinctTiers(steps))
        {
            return "the steps do not use distinct model tiers";
        }

        string? fileReason = ParallelGroupEnvironment.FileOverlapReason(plan, steps);
        if (fileReason is not null)
        {
            return fileReason;
        }

        foreach (string tier in ParallelGroupRules.DistinctTiers(steps))
        {
            FleetNodeDefinition[] candidates = ParallelGroupEnvironment.TierCandidates(_services.Fleet, tier);
            if (candidates.Length == 0)
            {
                return $"tier '{tier}' has no configured node";
            }

            bool ready = await WaitOutShortRestAsync(
                forceProbe => Task.WhenAll(candidates.Select(node => _services.Health.GetNodeAsync(node.Name, cancellationToken, forceProbe))),
                ShortRestWait,
                TimeSpan.FromSeconds(5),
                cancellationToken);
            if (!ready)
            {
                return $"no node in tier '{tier}' is ready";
            }
        }

        return null;
    }

    /// <summary>
    /// A machine that fails one request rests for a minute (see ResilientChatClient). Measured: a worker dropped one
    /// request as step 1 ended, and the group of three that started 18 s later ran one step at a time for its whole
    /// length. So a tier that is out only for that short rest is waited for before the group gives up on running in
    /// parallel; a machine that is slow or unreachable is not.
    /// </summary>
    internal static readonly TimeSpan ShortRestWait = TimeSpan.FromSeconds(75);

    internal static async Task<bool> WaitOutShortRestAsync(
        Func<bool, Task<NodeHealthSnapshot[]>> check,
        TimeSpan wait,
        TimeSpan poll,
        CancellationToken cancellationToken)
    {
        DateTimeOffset giveUp = DateTimeOffset.UtcNow + wait;
        for (bool again = false; ; again = true)
        {
            NodeHealthSnapshot[] health = await check(again);
            if (health.Any(snapshot => snapshot.Ready))
            {
                return true;
            }

            if (!health.Any(snapshot => snapshot.Failure == "request_failed") || DateTimeOffset.UtcNow >= giveUp)
            {
                return false;
            }

            await Task.Delay(poll, cancellationToken);
        }
    }

    /// <summary>What the plan runner does next after a try: run the step on its own, pick the ready steps again, or end the run.</summary>
    internal enum ParallelTurn
    {
        RunOneStep,
        PickAgain,
        EndRun
    }

    /// <summary>
    /// Runs the ready steps of the next step's parallel group side by side, when they can. Otherwise the result is
    /// RunOneStep with the step to run on its own.
    /// </summary>
    internal async Task<(ParallelTurn Turn, PlanStep Step)> TryRunAsync(string planId, PlanRecord current, PlanStep step,
        List<PlanStep> ready, CancellationToken cancellationToken)
    {
        int position = current.Steps.ToList().FindIndex(candidate => candidate.Id == step.Id);
        if (step.ParallelGroup is not null)
        {
            int groupEnd = ParallelGroupRules.GroupEnd(current.Steps, position);
            List<PlanStep> group = current.Steps
                .Skip(position)
                .Take(groupEnd - position)
                .Where(candidate => ready.Any(waiting => waiting.Id == candidate.Id))
                .ToList();
            if (group.Count > 1)
            {
                await _healer.PreflightChecksAsync(planId, group.Select(candidate => candidate.Id).ToList(), cancellationToken);
                current = _store.Get(planId)!;
                group = group
                    .Select(member => current.Steps.First(candidate => candidate.Id == member.Id))
                    .Where(member => member.Status == StepStatus.Pending)
                    .ToList();
                if (group.Count == 0)
                {
                    return (ParallelTurn.PickAgain, step);
                }

                if (group.Count > 1)
                {
                    string? fallbackReason = await ParallelFallbackReasonAsync(current, group, cancellationToken);
                    if (fallbackReason is null)
                    {
                        _store.AddEvent(planId, null, null, RunEventKind.ParallelStarted,
                            detail: $"Steps {string.Join(", ", group.Select(candidate => candidate.Id))} are starting concurrently on distinct ready tiers.");
                        if (!await RunGroupAsync(current, group, cancellationToken))
                        {
                            await _changedFiles.RecordAsync(planId);
                            return (ParallelTurn.EndRun, step);
                        }

                        return (ParallelTurn.PickAgain, step);
                    }

                    bool firstInGroup = position == 0 || current.Steps[position - 1].ParallelGroup != step.ParallelGroup;
                    if (firstInGroup)
                    {
                        _store.AddEvent(planId, null, null, RunEventKind.ParallelFallback,
                            detail: $"Parallel group '{step.ParallelGroup}' will run in order because {fallbackReason}.");
                    }
                }

                step = group[0];
            }
        }

        return (ParallelTurn.RunOneStep, step);
    }

    /// <summary>Runs one group's steps side by side: their first attempts, then the judging of each, then any retries in order.</summary>
    internal async Task<bool> RunGroupAsync(PlanRecord plan, IReadOnlyList<PlanStep> steps, CancellationToken cancellationToken) =>
        await new ParallelGroupRun(this, _stepRunner, plan, steps, cancellationToken).RunAsync();
}
