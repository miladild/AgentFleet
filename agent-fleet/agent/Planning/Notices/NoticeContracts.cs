namespace AgentFleet;

/// <summary>Tells the user about plan events. Callers do not wait for it, so a notice that is slow or fails never holds up a run.</summary>
internal interface IPlanNotifier
{
    /// <summary>Fire and forget: telling the user must never hold up, or break, the run.</summary>
    void Notify(PlanNotice notice);
}

/// <summary>
/// The figures behind a model regression notice: the steps the model finished on its own and the steps it worked, for the previous
/// week and for the current one.
/// </summary>
internal sealed record ModelRegressionNotice(
    string? Node,
    string Model,
    int PreviousStepsDoneOnOwn,
    int PreviousStepsWorked,
    int CurrentStepsDoneOnOwn,
    int CurrentStepsWorked,
    DateTimeOffset WeekStartUtc);

/// <summary>Sends model regression notices to the user.</summary>
internal interface IModelRegressionNoticeSender
{
    /// <summary>Sends one model regression notice.</summary>
    Task SendAsync(ModelRegressionNotice notice);
}

/// <summary>A regression that is new. It is sent once, and not again while the same regression stays open.</summary>
internal sealed record WeeklyFitNotice(string Node, string Model, string Summary, DateTimeOffset SinceUtc);

/// <summary>Sends weekly fit notices to the user.</summary>
internal interface IWeeklyFitNoticeSender
{
    /// <summary>Sends one weekly fit notice.</summary>
    Task SendAsync(WeeklyFitNotice notice);
}
