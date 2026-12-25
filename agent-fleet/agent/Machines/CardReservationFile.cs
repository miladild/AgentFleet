using System.Text.Json;

namespace AgentFleet;

/// <summary>The graphics card kept for an engine whose start program was run and that may load its model at any moment.</summary>
/// <param name="Kind">The kind of engine, as a machine's api setting names it.</param>
/// <param name="Port">The port on this computer that it will answer on.</param>
/// <param name="Until">When the card is no longer kept for it, whether it has answered or not.</param>
internal sealed record CardReservation(string Kind, int Port, DateTimeOffset Until);

/// <summary>
/// Keeps the graphics card for an engine that is starting, also when the backend that started it stops. <see cref="CardLockFile"/> ends
/// with the process, while the engine goes on loading, so a small file beside the lock says what is starting and until when it counts.
/// It is written before the start program is run and removed when the start has ended; one that is still there was left by a backend that
/// stopped in between.
/// The file must never shut the other engines out for good. So it counts for no longer than a start can take, by its own time and also by
/// the time since this process first saw it, whatever is done to the clock; and one that cannot be read or makes no sense does not count.
/// </summary>
/// <param name="path">The file. It is made when it is needed.</param>
/// <param name="time">The clock. Not set: the system clock.</param>
internal sealed class CardReservationFile(string path, TimeProvider? time = null)
{
    /// <summary>The longest time that a reservation counts.</summary>
    public static readonly TimeSpan Longest = JunieLauncher.LongestStart;

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Lock _gate = new();

    // The one this process wrote. Its own lease keeps the card for that start.
    private CardReservation? _own;

    // One that ended for this process, so that it does not count again when its file cannot be removed or the clock is set back.
    private CardReservation? _over;

    // The one that was found last, and when that was first.
    private CardReservation? _seen;
    private long _seenAt;
    private bool _warned;

    /// <summary>The file of this computer, the same one for every fleet process whichever user or folder it runs from.</summary>
    public static CardReservationFile Shared { get; } = new(Path.ChangeExtension(CardLockFile.DefaultPath(), ".starting.json"));

    /// <summary>Where it is logged that the file cannot be used. Not set: nowhere.</summary>
    public ILogger? Logger { get; set; }

    /// <summary>The reservation that another process left behind and that still counts, or null.</summary>
    public CardReservation? Find()
    {
        lock (_gate)
        {
            CardReservation? found = Read();
            if (found is null || found == _own || found == _over)
            {
                return null;
            }

            if (found != _seen)
            {
                _seen = found;
                _seenAt = _time.GetTimestamp();
            }

            // A time further ahead than any start takes was written before the clock was changed, and says nothing.
            TimeSpan left = found.Until - _time.GetUtcNow();
            if (left <= TimeSpan.Zero || left > Longest || _time.GetElapsedTime(_seenAt) >= Longest)
            {
                _over = found;
                return null;
            }

            return found;
        }
    }

    /// <summary>
    /// Keeps the card for an engine that this process is about to start, for as long as a start can take. A file that cannot be written
    /// is logged and is no reason not to start: the card is then only kept while this process runs.
    /// </summary>
    /// <param name="kind">The kind of engine.</param>
    /// <param name="port">The port it will answer on.</param>
    /// <returns>The reservation, to end it with; null when it could not be written.</returns>
    public CardReservation? Write(string kind, int port)
    {
        lock (_gate)
        {
            var reservation = new CardReservation(kind, port, _time.GetUtcNow() + Longest);
            try
            {
                AtomicFile.WriteAllText(path, JsonSerializer.Serialize(reservation), new AtomicWrite(Retries: 2));
                _own = reservation;
                return reservation;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // Without the exception's own text, which holds the path.
                Logger?.LogWarning("The graphics card could not be reserved on disk for {Engine} on port {Port} ({Error}). It is started all the same, " +
                    "but if the backend stops before it answers, the next one does not know that it is loading its model.",
                    NodeApi.LabelOf(kind), port, exception.GetType().Name);
                return null;
            }
        }
    }

    /// <summary>
    /// Ends a reservation: one this process wrote, because its start is over, or one that was found, because its engine answers. Another one
    /// that was written since stays.
    /// </summary>
    /// <param name="reservation">The reservation.</param>
    public void End(CardReservation reservation)
    {
        lock (_gate)
        {
            _over = reservation;
            Remove(reservation);
        }
    }

    private void Remove(CardReservation reservation)
    {
        try
        {
            if (Read() == reservation)
            {
                File.Delete(path);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            WarnOnce(exception);
        }
    }

    // What the file says, or null when there is none or it says nothing that can be used. Only the known engines count, so no text
    // of the file gets into a message.
    private CardReservation? Read()
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            CardReservation? found = JsonSerializer.Deserialize<CardReservation>(stream);
            return found is { Port: > 0 and <= ushort.MaxValue } && NodeApi.HoldsOneModel(found.Kind) ? found : null;
        }
        catch (JsonException)
        {
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            WarnOnce(exception);
            return null;
        }
    }

    private void WarnOnce(Exception exception)
    {
        if (!_warned)
        {
            _warned = true;
            Logger?.LogWarning("The file that keeps the graphics card for an engine that is starting cannot be read or removed ({Error}). " +
                "If the backend was restarted while an engine was starting, the card is not kept for that engine.", exception.GetType().Name);
        }
    }
}
