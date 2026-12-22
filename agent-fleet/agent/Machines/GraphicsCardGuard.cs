using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;

namespace AgentFleet;

/// <summary>What the graphics-card guard found beside a one-model engine.</summary>
/// <param name="Clear">True when no Ollama model holds graphics memory, so the engine may load its own model.</param>
/// <param name="Unloaded">The Ollama models the guard unloaded to make it so (empty when there was nothing to do).</param>
/// <param name="Reason">When the card is not clear: why, in words for the owner. No address is in it.</param>
internal sealed record CardVerdict(bool Clear, IReadOnlyList<string> Unloaded, string? Reason)
{
    /// <summary>The verdict when nothing holds the card.</summary>
    public static CardVerdict Free { get; } = new(true, [], null);
}

/// <summary>
/// Keeps an Ollama model and a one-model engine (Junie Local, Magnitude) from holding the same graphics card at the same time.
/// Neither server sees the memory the other takes after it has sized itself, so one making room for the other cannot be relied on;
/// two models too big for the card together can slow it to a crawl or freeze and restart the computer. Before the engine is asked to
/// load its model, the guard reads what the Ollama beside it holds (api/ps), unloads every model that has graphics memory (keep_alive 0,
/// the same call the engine turn-off makes) and reads again. If something still holds the card after the wait, the answer is no, with
/// the reason, and the engine is not asked. A model that runs on the processor alone holds no graphics memory and is left alone, and
/// an Ollama that is not running has nothing to clear. A clear answer is kept for a few seconds so a run of calls stays cheap.
/// </summary>
internal sealed class GraphicsCardGuard
{
    /// <summary>How long a clear answer is trusted before the Ollama beside the engine is read again.</summary>
    internal static readonly TimeSpan VerdictLifetime = TimeSpan.FromSeconds(3);

    // One read or unload call may take this long; a model that has to finish an answer first is waited for in the polls below.
    private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan PollEvery = TimeSpan.FromMilliseconds(500);
    private const int PollsToWait = 30;

    // One client for the whole backend, as the machine connector's handlers are meant to be used: no redirect is followed.
    private static readonly HttpClient SharedClient = new(MachineConnector.Shared.CreateHandler(allowAutoRedirect: false))
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    private readonly Func<HttpClient> _client;
    private readonly TimeProvider _time;
    private readonly Func<TimeSpan, CancellationToken, Task> _pause;
    private readonly ConcurrentDictionary<string, RootState> _entries = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The guard the backend uses: real HTTP, the system clock and real waits.</summary>
    public static GraphicsCardGuard Shared { get; } = new(() => SharedClient);

    /// <summary>Creates a guard. A test passes its own client and a pause that does not wait.</summary>
    /// <param name="client">Makes the client the Ollama is asked through.</param>
    /// <param name="time">The clock a clear answer is kept on. Not set: the system clock.</param>
    /// <param name="pause">Waits between two reads while a model unloads. Not set: a real wait.</param>
    public GraphicsCardGuard(Func<HttpClient> client, TimeProvider? time = null, Func<TimeSpan, CancellationToken, Task>? pause = null)
    {
        _client = client;
        _time = time ?? TimeProvider.System;
        _pause = pause ?? ((delay, cancellationToken) => Task.Delay(delay, cancellationToken));
    }

    /// <summary>The root address of the Ollama beside an engine at this address (the same computer, Ollama's own port).</summary>
    /// <param name="engineAddress">An address of the engine, such as its chat endpoint.</param>
    public static Uri OllamaRootBeside(Uri engineAddress) => OllamaAddress.RootOf(NodeApi.OllamaBeside(engineAddress));

    /// <summary>
    /// Makes sure no model of the Ollama at this root holds graphics memory, unloading the ones that do. Never throws for an Ollama
    /// that fails; only cancellation ends it early. Calls for one Ollama run one at a time, so a burst makes one check.
    /// </summary>
    /// <param name="ollamaRoot">The Ollama's root address.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <param name="trustRecent">True (the usual) to accept a clear answer from the last few seconds; false to read the Ollama again,
    /// as a check made after a model was asked a question must (that question may be what put it on the card).</param>
    public async Task<CardVerdict> EnsureClearAsync(Uri ollamaRoot, CancellationToken cancellationToken, bool trustRecent = true)
    {
        RootState entry = _entries.GetOrAdd(ollamaRoot.GetLeftPart(UriPartial.Authority), _ => new RootState());
        await entry.Gate.WaitAsync(cancellationToken);
        try
        {
            if (trustRecent && entry.ClearAt is { } clearAt && _time.GetUtcNow() - clearAt < VerdictLifetime)
            {
                return CardVerdict.Free;
            }

            CardVerdict verdict = await CheckAsync(ollamaRoot, cancellationToken);
            entry.ClearAt = verdict.Clear ? _time.GetUtcNow() : null;
            return verdict;
        }
        finally
        {
            entry.Gate.Release();
        }
    }

    private async Task<CardVerdict> CheckAsync(Uri root, CancellationToken cancellationToken)
    {
        CardReading read = await ReadAsync(root, cancellationToken);
        if (read.State == CardReadOutcome.Unreadable)
        {
            // Once more: a server that is busy loading may be slow to answer, and a verdict must not rest on one slow answer.
            await _pause(PollEvery, cancellationToken);
            read = await ReadAsync(root, cancellationToken);
        }

        switch (read.State)
        {
            case CardReadOutcome.NotThere:
                return CardVerdict.Free;
            case CardReadOutcome.Unreadable when !OllamaAddress.IsThisMachine(root):
                // Another computer's Ollama may be closed to this one by a firewall that drops the call instead of refusing it: nothing
                // can be known of it from here, and an engine there must not be shut out for that.
                return CardVerdict.Free;
            case CardReadOutcome.Unreadable:
                return new CardVerdict(false, [],
                    "Ollama is running on the same computer but did not say which models it holds, so the engine was left alone: " +
                    "an Ollama model and the engine's model on one graphics card can freeze or restart the computer. Try again, or stop Ollama.");
        }

        if (read.Holders.Count == 0)
        {
            return CardVerdict.Free;
        }

        var unloaded = new List<string>();
        foreach (OllamaApi.LoadedModel holder in read.Holders)
        {
            if (await UnloadAsync(root, holder.Name, cancellationToken))
            {
                unloaded.Add(holder.Name);
            }
        }

        IReadOnlyList<OllamaApi.LoadedModel> remaining = read.Holders;
        for (int poll = 0; poll < PollsToWait; poll++)
        {
            await _pause(PollEvery, cancellationToken);
            CardReading again = await ReadAsync(root, cancellationToken);
            if (again.State != CardReadOutcome.Unreadable)
            {
                remaining = again.State == CardReadOutcome.NotThere ? [] : again.Holders;
                if (remaining.Count == 0)
                {
                    return new CardVerdict(true, unloaded, null);
                }
            }
        }

        string names = string.Join(", ", remaining.Select(holder => $"{holder.Name} ({holder.VramMiB} MiB)"));
        return new CardVerdict(false, unloaded,
            $"Ollama still holds graphics memory on the same computer: {names}. The engine was left alone, because an Ollama model and the " +
            "engine's model on one graphics card can freeze or restart the computer. Unload it (ollama stop with the model's name) or stop Ollama, then try again.");
    }

    // What the Ollama holds now. A refused connection means it is not running: nothing to clear. An answer that is late, not a success
    // or not what it should be means it runs and cannot be read.
    private async Task<CardReading> ReadAsync(Uri root, CancellationToken cancellationToken)
    {
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(CallTimeout);
            using var request = new HttpRequestMessage(HttpMethod.Get, OllamaAddress.Endpoint(root, OllamaAddress.LoadedPath));
            using HttpResponseMessage response = await _client().SendAsync(request, limit.Token);
            if (!response.IsSuccessStatusCode)
            {
                return new CardReading(CardReadOutcome.Unreadable, []);
            }

            IReadOnlyList<OllamaApi.LoadedModel> loaded = OllamaApi.ParseLoaded(await response.Content.ReadAsStringAsync(limit.Token));
            return new CardReading(CardReadOutcome.Read, [.. loaded.Where(model => model.Vram > 0)]);
        }
        catch (HttpRequestException)
        {
            return new CardReading(CardReadOutcome.NotThere, []);
        }
        catch (Exception exception) when (exception is JsonException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return new CardReading(CardReadOutcome.Unreadable, []);
        }
    }

    // Asks the Ollama to drop a model at once. True when it accepted the request; the memory is given back when the model's last
    // answer has finished, which the polls wait for.
    private async Task<bool> UnloadAsync(Uri root, string model, CancellationToken cancellationToken)
    {
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(CallTimeout);
            using var request = new HttpRequestMessage(HttpMethod.Post, OllamaAddress.Endpoint(root, OllamaAddress.GeneratePath))
            {
                Content = JsonContent.Create(new Dictionary<string, object> { ["model"] = model, ["keep_alive"] = 0 })
            };
            using HttpResponseMessage response = await _client().SendAsync(request, limit.Token);
            return response.IsSuccessStatusCode;
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    private enum CardReadOutcome { Read, NotThere, Unreadable }

    private sealed record CardReading(CardReadOutcome State, IReadOnlyList<OllamaApi.LoadedModel> Holders);

    private sealed class RootState
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);

        public DateTimeOffset? ClearAt { get; set; }
    }
}
