namespace AgentFleet;

/// <summary>One question put to a ruler: who answers, on which tier, the prompt, and the single test file its reply may name (when there is one).</summary>
internal sealed record RulerAsk(string Ruler, string ReviewerTier, string Prompt, string? OnlyPath);
