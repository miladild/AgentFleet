namespace AgentFleet;

// A ruler's verdict on one round, with the failing items the ruling was asked about.
internal sealed record RulerVerdict(RulingRound Round, string Ruler, TestRulingVerdict Verdict, IReadOnlyList<string> Items);
