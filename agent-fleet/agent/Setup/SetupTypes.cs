namespace AgentFleet;

/// <summary>What the hub is reachable as: its name, its operating system, its addresses and the backend URLs on the local network.</summary>
internal sealed record HubInfo(string Hostname, string OsFamily, IReadOnlyList<string> Addresses, bool BackendOnLan, IReadOnlyList<string> BackendUrls);

/// <summary>The whole setup checklist as the web UI receives it: first-run state, readiness, hardware, suggestions and the checks.</summary>
internal sealed record SetupReport(
    bool FirstRun,
    bool Ready,
    HardwareInfo Hardware,
    IReadOnlyList<ModelSuggestion> Suggestions,
    string TriageSuggestion,
    HubInfo Hub,
    IReadOnlyList<SetupCheck> Checks);
