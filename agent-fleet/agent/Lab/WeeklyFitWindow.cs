namespace AgentFleet;

/// <summary>
/// The weekly window in the machine's local time. It opens on the configured day at the configured hour and stays open for
/// the configured number of hours, so it can run past midnight or on into the next week.
/// </summary>
internal static class WeeklyFitWindow
{
    /// <summary>When the window last opened, at or before the given local time.</summary>
    public static DateTime OpenedAt(DateTime local, FleetWeeklyProbeConfig settings)
    {
        int daysBack = ((int)local.DayOfWeek - (int)DayOf(settings) + 7) % 7;
        DateTime opened = local.Date.AddDays(-daysBack).AddHours(settings.StartHour);
        return opened <= local ? opened : opened.AddDays(-7);
    }

    /// <summary>Whether the window is open at the given local time.</summary>
    public static bool IsOpen(DateTime local, FleetWeeklyProbeConfig settings) =>
        local < OpenedAt(local, settings).AddHours(settings.Hours);

    /// <summary>When the window opens next. Always later than the given local time.</summary>
    public static DateTime NextOpening(DateTime local, FleetWeeklyProbeConfig settings) => OpenedAt(local, settings).AddDays(7);

    private static DayOfWeek DayOf(FleetWeeklyProbeConfig settings) =>
        FleetWeeklyProbeConfig.ParseDay(settings.DayOfWeek) ?? DayOfWeek.Sunday;
}
