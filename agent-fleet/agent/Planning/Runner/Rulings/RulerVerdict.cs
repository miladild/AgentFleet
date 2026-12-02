namespace AgentFleet;

/// <summary>A ruler's verdict on one round, with the failing items the ruling was asked about.</summary>
internal sealed record RulerVerdict(RulingRound Round, string Ruler, TestRulingVerdict Verdict, IReadOnlyList<string> Items);
