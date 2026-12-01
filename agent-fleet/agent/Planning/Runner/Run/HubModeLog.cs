using System.Collections.Concurrent;

namespace AgentFleet;

/// <summary>
/// Writes the run-log lines that name the hub mode: at the start of a run, and before an attempt when the mode has changed
/// since the run last logged it. Without a mode service nothing is written.
/// </summary>
internal sealed class HubModeLog(FleetPlanStore store, FleetModeService? mode)
{
    /// <summary>The run-log kind of the line that names the hub mode at the start of a run, or a change to it during the run.</summary>
    private const string FleetModeKind = "fleet-mode";

    // The hub mode each running plan last wrote to its log, so a change made while it runs is logged where it took effect.
    private readonly ConcurrentDictionary<string, FleetMode> _logged = new(StringComparer.Ordinal);

    // Written at the start of a run, after the harness options line.
    public void RunStarted(string planId)
    {
        if (mode is null)
        {
            return;
        }

        _logged[planId] = mode.Mode;
        store.AddEvent(planId, RunEvents.ForPlan(FleetModeKind, $"Hub mode at the start of the run: {ModeName(mode.Mode)}."));
    }

    // Before each attempt: the mode decides which machines a round may use, so a change mid-run explains a change of machine.
    public void BeforeAttempt(string planId, int stepId, int attempt)
    {
        if (mode is null)
        {
            return;
        }

        FleetMode now = mode.Mode;
        if (_logged.TryGetValue(planId, out FleetMode before) && before != now)
        {
            store.AddEvent(planId,
                RunEvents.ForStep(stepId, attempt, null, FleetModeKind, $"Hub mode changed from {ModeName(before)} to {ModeName(now)} during the run; rounds from here on follow the new mode."));
        }

        _logged[planId] = now;
    }

    private static string ModeName(FleetMode value) => value.ToString().ToLowerInvariant();
}
