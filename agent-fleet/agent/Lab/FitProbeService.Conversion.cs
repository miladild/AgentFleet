using System.Globalization;

namespace AgentFleet;

// Turning addresses, model names and status values into the forms the probe uses, and building the results returned to callers.
internal sealed partial class FitProbeService
{
    private static FitProbeStartResult Refused(string reason) => new(null, reason);

    private static FitProbeStartResult RefusedForConfirmation(string reason) => new(null, reason, NeedsConfirmation: true);

    private static string NormalizeAddress(Uri root) => MeasuringMachines.NormalizeAddress(root);

    private static string HostPort(Uri root) => root.HostNameType == UriHostNameType.IPv6
        ? $"[{root.Host}]:{root.Port.ToString(CultureInfo.InvariantCulture)}"
        : $"{root.IdnHost}:{root.Port.ToString(CultureInfo.InvariantCulture)}";

    private static string NormalizeModel(string model)
    {
        string trimmed = model.Trim();
        return trimmed.LastIndexOf(':') > trimmed.LastIndexOf('/') ? trimmed : trimmed + ":latest";
    }

    private static string StatusName(FitStatus status) => status switch
    {
        FitStatus.Ok => "ok",
        FitStatus.DoesNotFit => "doesNotFit",
        _ => "error"
    };

    private static FitStatus ParseStatus(string status) => status switch
    {
        "ok" => FitStatus.Ok,
        "doesNotFit" => FitStatus.DoesNotFit,
        _ => FitStatus.Error
    };

    internal static FitPoint ToPoint(FitProbeHistoryEntry entry) => new(
        entry.Context,
        ParseStatus(entry.Status),
        entry.GpuShare,
        entry.TokensPerSecond,
        entry.LoadSeconds,
        entry.Detail);

    private static FitProbeSizeResult ToResult(FitProbeHistoryEntry entry) => new(
        entry.Context,
        entry.Status,
        entry.GpuShare,
        entry.TokensPerSecond,
        entry.LoadSeconds,
        entry.Detail,
        entry.WhenUtc);

    private static FitProbeSizeResult ToResult(FitPoint point) => new(
        point.Context,
        StatusName(point.Status),
        point.GpuShare,
        point.TokensPerSecond,
        point.LoadSeconds,
        point.Detail,
        DateTimeOffset.UtcNow);
}
