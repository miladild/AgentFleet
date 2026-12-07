namespace AgentFleet;

/// <summary>
/// The delays and the time source of the plan runner. The defaults are the real ones; a test replaces them to run without
/// waiting or to hold the time still.
/// </summary>
internal sealed record PlanRunnerClock
{
    /// <summary>The wait before a machine is tried again, by the number of the try. Defaults to <see cref="DefaultTransientDelay"/>.</summary>
    public Func<int, TimeSpan> TransientDelay { get; init; } = DefaultTransientDelay;

    /// <summary>The wait itself, used for every delay the runner makes through it. Defaults to <see cref="Task.Delay(TimeSpan, CancellationToken)"/>.</summary>
    public Func<TimeSpan, CancellationToken, Task> DelayAsync { get; init; } = Task.Delay;

    /// <summary>The current time. Defaults to the system clock.</summary>
    public Func<DateTimeOffset> UtcNow { get; init; } = () => DateTimeOffset.UtcNow;

    /// <summary>
    /// The pause before an infrastructure retry: 30 seconds, doubling (1, 2, 4 and 8 minutes), then 15 minutes at most. About
    /// 20 percent of jitter either way spreads the retries of several steps.
    /// </summary>
    internal static TimeSpan DefaultTransientDelay(int wait) =>
        TimeSpan.FromTicks(Math.Min(
            TimeSpan.FromMinutes(15).Ticks,
            (long)(TimeSpan.FromSeconds(Math.Min(30 * Math.Pow(2, wait), 15 * 60)).Ticks * (0.8 + Random.Shared.NextDouble() * 0.4))));
}
