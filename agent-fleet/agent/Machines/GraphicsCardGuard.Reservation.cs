namespace AgentFleet;

/// <summary>
/// The graphics card kept for an engine that the backend was starting when it stopped or was restarted. The engine goes on loading, but
/// nothing listens at its port yet, so the other checks take it for one that does not run. Until it answers, or has had the time a start
/// can take, no other server on this computer gets the card (see <see cref="CardReservationFile"/>).
/// </summary>
internal sealed partial class GraphicsCardGuard
{
    /// <summary>Where a start is noted for the backend that may come after this one. Not set: nowhere.</summary>
    public CardReservationFile? Reservations { get; init; }

    // Refuses the card to a server at this address while it is kept for another one. An engine that answers can be asked to
    // unload like any other, so the reservation ends there.
    private async Task<CardVerdict?> KeptForStartAsync(Uri address, CancellationToken cancellationToken)
    {
        if (StartingBeside(address) is not { } starting)
        {
            return null;
        }

        if (await AnswersAsync(starting, cancellationToken))
        {
            Reservations?.End(starting);
            return null;
        }

        return new CardVerdict(false, [],
            $"The graphics card is kept for {NodeApi.LabelOf(starting.Kind)} on port {starting.Port}: the fleet's backend stopped or was restarted while " +
            $"that was starting, and it may load its model at any moment. Try again when it answers; after {CardReservationFile.Longest.TotalMinutes:0.#} minutes at most the card is free again.");
    }

    private CardReservation? StartingBeside(Uri address) =>
        Reservations is { } file && OllamaAddress.IsThisMachine(address) && file.Find() is { } starting && starting.Port != address.Port ? starting : null;

    // Any answer counts. It is asked without its key, because the port comes from a file that other programs can write too.
    private async Task<bool> AnswersAsync(CardReservation starting, CancellationToken cancellationToken)
    {
        if (!_isListening(starting.Port))
        {
            return false;
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(CallTimeout);
        try
        {
            using HttpResponseMessage response = await _client().GetAsync(
                InstalledEngines.Engine(starting.Kind, starting.Port).ModelsEndpoint, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            return true;
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }
}
