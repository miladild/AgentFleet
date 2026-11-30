using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace AgentFleet;

internal sealed record SetupAction(string Kind, string Label, string? Url = null, string? Model = null, string? Tab = null);

internal sealed record SetupCheck(
    string Id,
    string Area,
    string Status,
    string Title,
    string Detail,
    string? Fix = null,
    string? Command = null,
    SetupAction? Action = null);

internal sealed record HubInfo(string Hostname, string OsFamily, IReadOnlyList<string> Addresses, bool BackendOnLan, IReadOnlyList<string> BackendUrls);

internal sealed record SetupReport(
    bool FirstRun,
    bool Ready,
    HardwareInfo Hardware,
    IReadOnlyList<ModelSuggestion> Suggestions,
    string TriageSuggestion,
    HubInfo Hub,
    IReadOnlyList<SetupCheck> Checks);
