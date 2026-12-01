namespace AgentFleet;

/// <summary>The project as a step began: every file's full path, and the text of the step's own files as they were then.</summary>
internal sealed record StepStartFiles(IReadOnlySet<string> FilesAtStart, IReadOnlyDictionary<string, string> ContentAtStart);
