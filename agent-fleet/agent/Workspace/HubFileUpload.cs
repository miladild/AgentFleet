namespace AgentFleet;

/// <summary>
/// A hub file and the worker path it is uploaded to; the two always travel together.
/// </summary>
internal sealed record HubFileUpload(string Source, string Destination);
