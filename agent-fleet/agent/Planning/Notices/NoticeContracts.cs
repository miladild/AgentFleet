namespace AgentFleet;

internal interface IPlanNotifier
{
    /// <summary>Fire and forget: telling the user must never hold up, or break, the run.</summary>
    void Notify(PlanNotice notice);
}

internal sealed record ModelRegressionNotice(
    string? Node,
    string Model,
    int PreviousStepsDoneOnOwn,
    int PreviousStepsWorked,
    int CurrentStepsDoneOnOwn,
    int CurrentStepsWorked,
    DateTimeOffset WeekStartUtc);

internal interface IModelRegressionNoticeSender
{
    Task SendAsync(ModelRegressionNotice notice);
}

/// <summary>A regression that is new. It is sent once, and not again while the same regression stays open.</summary>
internal sealed record WeeklyFitNotice(string Node, string Model, string Summary, DateTimeOffset SinceUtc);

internal interface IWeeklyFitNoticeSender
{
    Task SendAsync(WeeklyFitNotice notice);
}
