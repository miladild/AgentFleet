namespace AgentFleet;

/// <summary>Which of the runners whose summary was read printed it: Jest or Vitest (neither when it was pytest).</summary>
internal sealed record SummaryRunner(bool Jest, bool Vitest);
