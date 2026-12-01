namespace AgentFleet;

// A point where a ruling ends with nothing changed: the run-log class and the detail written for it.
internal sealed record RulingStop(string Verdict, string Detail);
