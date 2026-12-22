namespace AgentFleet;

/// <summary>
/// Puts a node's key on every request that goes out to it, read at the moment the request is sent. A key that changes while the
/// backend runs (Junie Local's, when it is installed again) is used from then on without a restart, and the chat client never
/// holds a copy of it. A request to a kind of server that takes no key is left as it is.
/// </summary>
internal sealed class NodeKeyHandler(string? api, HttpMessageHandler inner) : DelegatingHandler(inner)
{
    /// <inheritdoc/>
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        NodeApi.WithKey(request, api);
        return base.SendAsync(request, cancellationToken);
    }
}
