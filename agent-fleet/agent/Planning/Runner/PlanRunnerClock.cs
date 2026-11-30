namespace AgentFleet;

/// <summary>
/// The delays and the time source of the plan runner. The defaults are the real ones; a test replaces them to run without
/// waiting or to hold the time still.
/// </summary>
internal sealed record PlanRunnerClock
{
    /// <summary>The wait before a machine is tried again, by the number of the try. Defaults to the machine assignment's wait.</summary>
    public Func<int, TimeSpan> TransientDelay { get; init; } = MachineAssignment.DefaultTransientDelay;

    /// <summary>The wait itself, used for every delay the runner makes through it. Defaults to <see cref="Task.Delay(TimeSpan, CancellationToken)"/>.</summary>
    public Func<TimeSpan, CancellationToken, Task> DelayAsync { get; init; } = Task.Delay;

    /// <summary>The current time. Defaults to the system clock.</summary>
    public Func<DateTimeOffset> UtcNow { get; init; } = () => DateTimeOffset.UtcNow;
}
