namespace AgentFleet;

/// <summary>The step a notice is about, when there is one: its number and title.</summary>
internal sealed record NoticeStep(int? StepId, string? StepTitle);
