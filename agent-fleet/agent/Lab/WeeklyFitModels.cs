namespace AgentFleet;

/// <summary>What a weekly measurement found worse than the one before. It stays open until a later weekly run finds no regression.</summary>
internal sealed record WeeklyFitRegression(string Model, DateTimeOffset Since, string Summary);

/// <summary>An open regression as the status endpoint shows it.</summary>
internal sealed record WeeklyFitRegressionView(DateTimeOffset Since, string Summary);

internal sealed record WeeklyFitNodeStatus(string Name, string Model, DateTimeOffset? LastMeasuredUtc, WeeklyFitRegressionView? Regression);

/// <summary>The weekly measurement's settings, when its next window opens, when it last completed, and each machine it covers.</summary>
internal sealed record WeeklyFitStatus(
    bool Enabled,
    string DayOfWeek,
    int StartHour,
    int Hours,
    DateTimeOffset? NextWindowStartUtc,
    DateTimeOffset? LastRunUtc,
    IReadOnlyList<WeeklyFitNodeStatus> Nodes);

/// <summary>A regression that is new. It is sent once, and not again while the same regression stays open.</summary>
internal sealed record WeeklyFitNotice(string Node, string Model, string Summary, DateTimeOffset SinceUtc);

internal interface IWeeklyFitNoticeSender
{
    Task SendAsync(WeeklyFitNotice notice);
}
