namespace AgentFleet;

/// <summary>Work that starts once the host has started. The stop side is registered where the work is created.</summary>
internal static class FleetStartupTasks
{
    /// <summary>
    /// Starts the plan runner once the host has started. Plans that were mid-run when the backend last stopped resume
    /// here; approved plans reach the runner through the store's event.
    /// </summary>
    public static void StartFleetPlanRunner(this WebApplication app, PlanRunner planRunner) =>
        app.Lifetime.ApplicationStarted.Register(() => planRunner.Start(app.Lifetime.ApplicationStopping));

    /// <summary>
    /// Starts the weekly fit measurement of the workers once the host has started. It stays off unless the config's
    /// weeklyProbe block turns it on.
    /// </summary>
    public static void StartFleetWeeklyFitProbe(this WebApplication app, WeeklyFitProbeService weeklyFitProbe) =>
        app.Lifetime.ApplicationStarted.Register(() => _ = weeklyFitProbe.StartAsync(app.Lifetime.ApplicationStopping));
}
