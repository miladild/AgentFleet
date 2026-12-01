namespace AgentFleet;

/// <summary>What a ruler's answer came to: the verdict it gave, the text for the log when it gave none, and how long each ask took.</summary>
internal readonly record struct RulerAnswer(TestRulingVerdict Verdict, string NoVerdictLog, string Timing);
