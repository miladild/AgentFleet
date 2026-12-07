namespace AgentFleet;

/// <summary>
/// The run-log writers a step's rounds record into: its run contexts, the classification of its rounds, and the files it changed.
/// </summary>
internal sealed record StepRecording(PlanRunContexts Contexts, RoundRecorder Rounds, ChangedFilesLog ChangedFiles);
