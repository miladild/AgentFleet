namespace AgentFleet;

/// <summary>
/// Steps of one parallel group: whether they can run side by side, and running them. The pure rules are in Domain/ParallelGroupRules.cs,
/// the checks that read the project folder and the fleet settings are in ParallelGroupEnvironment.cs, and the run of one group is in
/// ParallelGroupRunner.Run.cs.
/// </summary>
internal sealed partial class ParallelGroupRunner
{
    private readonly IStepRoundRunStore _store;
    private readonly PlanRunnerOptions _options;
    private readonly PlanRunnerServices _services;
    private readonly CheckHealer _healer;
    private readonly ChangedFilesLog _changedFiles;
    private readonly ParallelGroupRunCollaborators _collaborators;

    /// <summary>
    /// The parallel-group runner. <paramref name="core"/> holds the store, the tools, the settings, the optional services and the
    /// clock; the other parts are the ones a group's steps run through. The plan runner builds one and asks it to try each group.
    /// </summary>
    public ParallelGroupRunner(PlanRunnerCore core, ParallelGroupStepRunners runners, ParallelGroupSupport support,
        CheckHealer healer, ChangedFilesLog changedFiles)
    {
        _store = core.Store;
        _options = core.Options;
        _services = core.Services;
        _healer = healer;
        _changedFiles = changedFiles;
        _collaborators = new ParallelGroupRunCollaborators(core.Store, core.Tools.Snapshots, core.Tools.Completion, core.Clock, runners.StepRunner, runners.ModelAttempts,
            support.StartingState, support.Machines, support.Rounds, support.Parking, support.Contexts, support.Baselines);
    }

    // The reason the steps cannot run side by side, or null when they can. The checks run in the order the reasons are weighed.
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
            string? unreadyReason = await TierUnreadyReasonAsync(_services.Fleet, _services.Health, tier, cancellationToken);
            if (unreadyReason is not null)
            {
                return unreadyReason;
            }
        }

        return null;
    }

    // The reason a tier cannot take a step beside another, or null when one of its nodes is ready.
    private static async Task<string?> TierUnreadyReasonAsync(FleetOptions fleet, FleetHealthMonitor health, string tier, CancellationToken cancellationToken)
    {
        FleetNodeDefinition[] candidates = ParallelGroupEnvironment.TierCandidates(fleet, tier);
        if (candidates.Length == 0)
        {
            return $"tier '{tier}' has no configured node";
        }

        bool ready = await WaitOutShortRestAsync(
            forceProbe => Task.WhenAll(candidates.Select(node => health.GetNodeAsync(node.Name, cancellationToken, forceProbe))),
            ShortRestWait,
            TimeSpan.FromSeconds(5),
            cancellationToken);
        return ready ? null : $"no node in tier '{tier}' is ready";
    }

    /// <summary>
    /// A machine that fails one request rests for a minute (see ResilientChatClient). Measured: a worker dropped one
    /// request as step 1 ended, and the group of three that started 18 s later ran one step at a time for its whole
    /// length. So a tier that is out only for that short rest is waited for before the group gives up on running in
    /// parallel; a machine that is slow or unreachable is not.
    /// </summary>
    internal static readonly TimeSpan ShortRestWait = TimeSpan.FromSeconds(75);

    /// <summary>
    /// Polls the nodes of a tier until one is ready. It gives up when the failures are not a short rest, or when the wait has run
    /// out. Returns whether a node became ready.
    /// </summary>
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
        /// <summary>Run the step on its own, one at a time.</summary>
        RunOneStep,

        /// <summary>Pick the ready steps again: the group had no pending step left, or it ran through without a harder stop.</summary>
        PickAgain,

        /// <summary>End the run, because a harder stop was recorded.</summary>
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
        if (step.ParallelGroup is null)
        {
            return (ParallelTurn.RunOneStep, step);
        }

        List<PlanStep> group = ReadyGroupMembers(current, position, ready);
        if (group.Count <= 1)
        {
            return (ParallelTurn.RunOneStep, step);
        }

        await _healer.PreflightChecksAsync(planId, [.. group.Select(candidate => candidate.Id)], cancellationToken);
        current = _store.Get(planId)!;
        group = PendingMembers(current, group);
        if (group.Count == 0)
        {
            return (ParallelTurn.PickAgain, step);
        }

        if (group.Count > 1)
        {
            string? fallbackReason = await ParallelFallbackReasonAsync(current, group, cancellationToken);
            if (fallbackReason is null)
            {
                return (await RunStartedGroupAsync(planId, current, group, cancellationToken), step);
            }

            RecordParallelFallback(planId, current, position, step, fallbackReason);
        }

        return (ParallelTurn.RunOneStep, group[0]);
    }

    // The group's steps that are ready. A step in the hub's last try runs on its own, because a group chooses machines by tier.
    private static List<PlanStep> ReadyGroupMembers(PlanRecord current, int position, List<PlanStep> ready)
    {
        int groupEnd = ParallelGroupRules.GroupEnd(current.Steps, position);
        return [.. current.Steps
            .Skip(position)
            .Take(groupEnd - position)
            .Where(candidate => ready.Any(waiting => waiting.Id == candidate.Id) && !StepPass.InHubLastTry(current, candidate.Id))];
    }

    private static List<PlanStep> PendingMembers(PlanRecord current, List<PlanStep> group) =>
        [.. group
            .Select(member => current.Steps.First(candidate => candidate.Id == member.Id))
            .Where(member => member.Status == StepStatus.Pending)];

    private async Task<ParallelTurn> RunStartedGroupAsync(string planId, PlanRecord current, List<PlanStep> group, CancellationToken cancellationToken)
    {
        _store.AddEvent(planId,
            RunEvents.ForPlan(RunEventKind.ParallelStarted, $"Steps {string.Join(", ", group.Select(candidate => candidate.Id))} are starting concurrently on distinct ready tiers."));
        if (await RunGroupAsync(current, group, cancellationToken))
        {
            return ParallelTurn.PickAgain;
        }

        await _changedFiles.RecordAsync(planId);
        return ParallelTurn.EndRun;
    }

    private void RecordParallelFallback(string planId, PlanRecord current, int position, PlanStep step, string fallbackReason)
    {
        bool firstInGroup = position == 0 || current.Steps[position - 1].ParallelGroup != step.ParallelGroup;
        if (!firstInGroup)
        {
            return;
        }

        _store.AddEvent(planId,
            RunEvents.ForPlan(RunEventKind.ParallelFallback, $"Parallel group '{step.ParallelGroup}' will run in order because {fallbackReason}."));
    }

    /// <summary>Runs one group's steps side by side: their first attempts, then the judging of each, then any retries in order.</summary>
    internal async Task<bool> RunGroupAsync(PlanRecord plan, IReadOnlyList<PlanStep> steps, CancellationToken cancellationToken) =>
        await new ParallelGroupRun(_collaborators, plan, steps, cancellationToken).RunAsync();
}
