namespace AgentFleet;

/// <summary>The log and timing texts of a ruler's answer so far, carried into the next ask made in the same conversation.</summary>
internal sealed record RulerAnswerLog(string Log, string Timing);
