using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet;

/// <summary>
/// The log of the graphics card changing hands: one line for each switch, with the server that asked, what was unloaded for it, the card's
/// memory before and after, and whether the server got the card. A server that has the card and asks again leaves no line.
/// </summary>
internal sealed partial class GraphicsCardGuard
{
    private readonly Dictionary<ComputerState, SwitchResult> _lastSwitches = [];
    private ILogger _logger = NullLogger.Instance;

    /// <summary>Sets where the switches are logged. Not called: nowhere.</summary>
    /// <param name="logger">The log.</param>
    public void UseLogger(ILogger logger) => _logger = logger;

    // Takes the card for one server (see LeaseAsync) and logs it when the card changes hands. A confirm has the last word on a lease before
    // it is logged; it gives the lease back itself when it says no or fails.
    private async Task<CardLease> SwitchAsync(Uri address, ComputerState computer, OpenRequests own,
        Func<CardSwitch, Task<(CardVerdict Verdict, bool Busy)>> check, CancellationToken cancellationToken, Uri? keepWhileAnswering = null,
        Func<CardLease, CardSwitch, Task<CardLease>>? confirm = null)
    {
        var change = new CardSwitch();
        CardLease lease = await LeaseAsync(computer, own, CheckAsync, cancellationToken, keepWhileAnswering);
        lease = confirm is null ? lease : await confirm(lease, change);
        LogSwitch(address, computer, new SwitchResult(own.Server, string.Join(", ", change.Unloaded.Distinct()), lease.Verdict.Clear), change);
        return lease;

        // Everything that can fail or be cancelled is done here, before the lease is given: a lease that is lost would block the card.
        async Task<(CardVerdict Verdict, bool Busy)> CheckAsync()
        {
            if (await KeptForStartAsync(address, cancellationToken) is { } kept)
            {
                return (kept, true);
            }

            if (change.Before is null && !HadCardLast(computer, own.Server))
            {
                change.Before = await MemoryForLogAsync(address, cancellationToken);
            }

            change.After = null;
            (CardVerdict verdict, bool busy) = await check(change);
            change.Unloaded.AddRange(verdict.Unloaded);
            if (change.After is null && change.Before is not null && (verdict.Unloaded.Count > 0 || !busy))
            {
                change.After = await MemoryForLogAsync(address, cancellationToken);
            }

            return (verdict, busy);
        }
    }

    private async Task<CardMemory?> MemoryForLogAsync(Uri address, CancellationToken cancellationToken) =>
        ReadMemory is { } read && OllamaAddress.IsThisMachine(address) ? (await read(cancellationToken)).Memory : null;

    private bool HadCardLast(ComputerState computer, string server)
    {
        lock (_lastSwitches)
        {
            return _lastSwitches.TryGetValue(computer, out SwitchResult? last) && last.Clear && last.Server == server;
        }
    }

    // Magnitude's program says "stopped" also when no model was loaded, so the same server with the same unloads as the last time is an
    // ordinary request, not a switch. A refusal with nothing unloaded changed nothing; whoever asked logs its reason.
    private void LogSwitch(Uri address, ComputerState computer, SwitchResult result, CardSwitch change)
    {
        bool unloaded = result.Unloaded.Length > 0;
        if (!result.Clear && !unloaded)
        {
            return;
        }

        SwitchResult? last;
        lock (_lastSwitches)
        {
            last = _lastSwitches.GetValueOrDefault(computer);
            _lastSwitches[computer] = result;
        }

        if (result != last && (unloaded || (last is not null && last.Server != result.Server)))
        {
            _logger.LogInformation(
                "Graphics card of {Computer} for: {Server}. Unloaded: {Unloaded}. Memory in use before: {Before}, after: {After}. Result: {Result}.",
                OllamaAddress.IsThisMachine(address) ? "this computer" : "another computer", result.Server, unloaded ? result.Unloaded : "nothing",
                Describe(change.Before), Describe(change.After), result.Clear ? "it may use the card" : "refused");
        }
    }

    private static string Describe(CardMemory? memory) => memory is null ? "not read" : $"{memory.UsedMiB} of {memory.TotalMiB} MiB";

    // What is gathered while one server asks for the card. The memory is null when it was not read.
    private sealed class CardSwitch
    {
        public List<string> Unloaded { get; } = [];

        public CardMemory? Before { get; set; }

        public CardMemory? After { get; set; }
    }

    private sealed record SwitchResult(string Server, string Unloaded, bool Clear);
}
