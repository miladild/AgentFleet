namespace AgentFleet;

/// <summary>What is wrong with a check: the defect found, the output it printed, and the model's hint about it (null when the model gave none).</summary>
internal sealed record CheckProblem(CheckDefect Defect, string? Output, ModelBlocker? Hint);
