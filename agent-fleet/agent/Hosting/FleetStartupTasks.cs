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
    /// Once the host has started, removes in the background the hub command temp folders that earlier runs left behind because a
    /// process still held them (see <see cref="CommandTempFolders.SweepStale"/>).
    /// </summary>
    public static void SweepStaleCommandTemp(this WebApplication app) =>
        app.Lifetime.ApplicationStarted.Register(() => _ = Task.Run(() => CommandTempFolders.SweepStale(CommandTempFolders.StaleAge)));
}
