namespace AgentFleet;

/// <summary>The Setup line for the weekly measurement: a warning for a regression, ok when the last run found none.</summary>
internal static class WeeklyFitCheck
{
    /// <summary>Builds the weekly-measurement Setup line from the machines' open regressions and the time of the last run.</summary>
    public static SetupCheck Build(IReadOnlyList<WeeklyFitNodeStatus> nodes, DateTimeOffset? lastRunUtc)
    {
        string[] regressed = nodes
            .Where(node => node.Regression is not null)
            .Select(node => $"{node.Name} ({node.Model}): {node.Regression!.Summary}. Speed only, not coding skill.")
            .ToArray();
        if (regressed.Length > 0)
        {
            return new SetupCheck("weekly-fit", "machines", SetupCheckStatus.Warn, "Weekly fit measurement", string.Join(" ", regressed));
        }

        return lastRunUtc is { } last
            ? new SetupCheck("weekly-fit", "machines", SetupCheckStatus.Ok, "Weekly fit measurement",
                $"No regression in the last weekly measurement ({last:yyyy-MM-dd} UTC).")
            : new SetupCheck("weekly-fit", "machines", SetupCheckStatus.Info, "Weekly fit measurement",
                "No weekly measurement has run yet.");
    }
}
