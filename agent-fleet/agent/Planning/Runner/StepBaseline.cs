namespace AgentFleet;

/// <summary>
/// A step's start state as stored beside its plan: what the project held before the step's first model call, which files the
/// step had to create, and (in a git project) what the work looked like then. Paths are full paths inside the project folder,
/// compared with the platform's path comparer.
/// </summary>
internal sealed record StepBaseline(
    string StepFingerprint,
    DateTimeOffset TakenUtc,
    IReadOnlySet<string> FilesAtStart,
    IReadOnlyDictionary<string, string> ContentAtStart,
    IReadOnlyList<string> FilesToCreate,
    PlanTools.WorkSnapshot? Work);
