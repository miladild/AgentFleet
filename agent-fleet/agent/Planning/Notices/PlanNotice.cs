namespace AgentFleet;

/// <summary>
/// The few moments of a plan run that are worth telling the user about, each told once: a step was parked, the run ended
/// with steps that need the user, the plan is done, the run deadline passed. Kind is the run event's name.
/// </summary>
/// <param name="Kind">The run event's name, as the run log writes it.</param>
/// <param name="Plan">The plan's id, title and step counts at the time of the event.</param>
/// <param name="Step">The step the event is about: its id and title.</param>
/// <param name="Cause">What stopped a parked step, in a few fixed words ("check", "environment", "working-time", "no-change"...). Never output or file contents.</param>
/// <param name="AtUtc">When the event happened, in UTC.</param>
internal sealed record PlanNotice(
    string Kind,
    NoticePlan Plan,
    NoticeStep Step,
    string? Cause,
    DateTimeOffset AtUtc);
