namespace AgentFleet;

/// <summary>Work that starts once the host has started. The stop side is registered where the work is created.</summary>
internal static class FleetStartupTasks
{
    // Plans that were mid-run when the backend last stopped resume here; approved plans reach the runner through the store's event.
    public static void StartFleetPlanRunner(this WebApplication app, PlanRunner planRunner) =>
        app.Lifetime.ApplicationStarted.Register(() => planRunner.Start(app.Lifetime.ApplicationStopping));

    // The weekly fit measurement of the workers (see WeeklyFitProbeService). Off unless the config's weeklyProbe block turns it on.
    public static void StartFleetWeeklyFitProbe(this WebApplication app, WeeklyFitProbeService weeklyFitProbe) =>
        app.Lifetime.ApplicationStarted.Register(() => _ = weeklyFitProbe.StartAsync(app.Lifetime.ApplicationStopping));
}
