using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>
/// Sends a Magnitude node's requests under the id Magnitude gives the model. Magnitude answers a request that names a model by
/// another app's name (the Ollama tag a node is set up with) only while that model is loaded; with nothing loaded it refuses the
/// name with "model not found" and loads only by its own id ("local:..."). Found on the hub: the first request after an idle
/// unload failed. The id comes from the server's model list, matched by name or id as the health check does, and is kept until a
/// request fails, so a model pulled again (a new id) is found again. When the list cannot be read, the configured name is sent.
/// </summary>
internal sealed class MagnitudeModelClient : IChatClient
{
    private readonly string _model;
    private readonly Func<string, IChatClient> _clientFor;
    private readonly Func<CancellationToken, Task<IReadOnlyList<MagnitudeModels.Entry>>> _readModels;
    private readonly SemaphoreSlim _resolving = new(1, 1);
    private IChatClient? _resolved;

    /// <summary>Makes the client for a node's configured model.</summary>
    /// <param name="model">The model the node names.</param>
    /// <param name="clientFor">Makes the plain chat client for one model id.</param>
    /// <param name="readModels">Reads the server's model list.</param>
    public MagnitudeModelClient(string model, Func<string, IChatClient> clientFor,
        Func<CancellationToken, Task<IReadOnlyList<MagnitudeModels.Entry>>> readModels)
    {
        _model = model;
        _clientFor = clientFor;
        _readModels = readModels;
    }

    /// <inheritdoc/>
    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        IChatClient client = await ClientAsync(cancellationToken);
        bool answered = false;
        try
        {
            ChatResponse response = await client.GetResponseAsync(messages, options, cancellationToken);
            answered = true;
            return response;
        }
        finally
        {
            if (!answered) Forget(client);
        }
    }

    /// <inheritdoc/>
    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        IChatClient client = await ClientAsync(cancellationToken);
        bool finished = false;
        try
        {
            await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync(messages, options, cancellationToken))
            {
                yield return update;
            }

            finished = true;
        }
        finally
        {
            if (!finished) Forget(client);
        }
    }

    /// <inheritdoc/>
    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceType == typeof(MagnitudeModelClient) ? this : (_resolved ?? _clientFor(_model)).GetService(serviceType, serviceKey);

    /// <inheritdoc/>
    public void Dispose()
    {
        // Nothing to release: a request still running on a retired client may yet need the lock, and it holds no handle.
    }

    /// <summary>The id requests are sent under: Magnitude's id for the configured model, or the configured name when none is found.</summary>
    internal static string ModelIdFor(string model, IReadOnlyList<MagnitudeModels.Entry> entries) =>
        entries.FirstOrDefault(entry => MagnitudeModels.Matches(entry, model))?.Id ?? model;

    private async Task<IChatClient> ClientAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _resolved) is { } known) return known;
        await _resolving.WaitAsync(cancellationToken);
        try
        {
            if (_resolved is { } settled) return settled;
            string id;
            try
            {
                id = ModelIdFor(_model, await _readModels(cancellationToken));
            }
            catch (Exception exception) when (MagnitudeModels.IsReadFailure(exception) || exception is TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                // The server will say what is wrong with the name; the list is read again on the next request.
                return _clientFor(_model);
            }

            Volatile.Write(ref _resolved, _clientFor(id));
            return _resolved;
        }
        finally
        {
            _resolving.Release();
        }
    }

    // A request that failed may have failed because the id is stale; the next request reads the list again.
    private void Forget(IChatClient client) => Interlocked.CompareExchange(ref _resolved, null, client);
}
