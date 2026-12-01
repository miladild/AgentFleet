namespace AgentFleet;

// A hub file and the worker path it is uploaded to: always passed together.
internal sealed record HubFileUpload(string Source, string Destination);
