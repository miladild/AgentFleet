namespace AgentFleet;

/// <summary>The project files a model call changed (paths inside the project) and the project as it stands after it.</summary>
/// <param name="After">The changed and new files now, for a checkpoint; null when git could not tell.</param>
internal sealed record WorkChange(IReadOnlyList<string> Files, PlanTools.WorkSnapshot? After);
