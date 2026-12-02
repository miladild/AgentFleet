namespace AgentFleet;

/// <summary>The tier, machine and role one plan runner call asks for, and whether the call offers a dispute or a web lookup.</summary>
internal sealed record RunnerCallRequest(string Tier, string? Machine, string? Role, bool OfferDispute, bool OfferWeb);
