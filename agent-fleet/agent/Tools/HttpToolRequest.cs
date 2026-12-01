namespace AgentFleet;

/// <summary>The arguments of one http_request call as the model wrote them: the address, the method, the header lines and the body.</summary>
internal sealed record HttpToolRequest(string Url, string? Method, string? Headers, string? Body);
