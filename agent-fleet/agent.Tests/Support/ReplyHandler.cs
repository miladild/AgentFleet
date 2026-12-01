namespace AgentFleet.Tests;

// A fake HTTP handler that answers every request with what the reply function returns, and keeps the address of each request.
internal sealed class ReplyHandler(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
{
    public List<Uri?> Requests { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request.RequestUri);
        return Task.FromResult(reply(request));
    }
}
