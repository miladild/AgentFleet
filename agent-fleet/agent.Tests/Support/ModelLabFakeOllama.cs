using System.Net;
using System.Text;

namespace AgentFleet.Tests;

/// <summary>
/// A fake Ollama machine for the model lab. It answers each method and path with the reply configured for "METHOD /path"
/// (an empty object when none is configured), can hold a create request for a while, and keeps every request it received.
/// </summary>
internal sealed class ModelLabFakeOllama : HttpMessageHandler
{
    /// <summary>One request as the machine received it.</summary>
    internal sealed record Call(HttpMethod Method, string Path, string Body, byte[]? Raw = null);

    /// <summary>Every request in arrival order.</summary>
    public List<Call> Calls { get; } = [];

    /// <summary>The status and JSON text of the reply for each "METHOD /path" key.</summary>
    public Dictionary<string, (HttpStatusCode Status, string Body)> Replies { get; } = [];

    /// <summary>How long a create request is held before it is answered.</summary>
    public TimeSpan CreateDelay { get; set; }

    /// <summary>The requests with one method and path, in arrival order.</summary>
    public List<Call> CallsTo(HttpMethod method, string path)
    {
        lock (Calls)
        {
            return Calls.Where(call => call.Method == method && call.Path == path).ToList();
        }
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        byte[] raw = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        string body = Encoding.UTF8.GetString(raw);
        string path = request.RequestUri!.AbsolutePath;
        lock (Calls)
        {
            Calls.Add(new Call(request.Method, path, body, raw));
        }

        if (path == "/api/create" && CreateDelay > TimeSpan.Zero)
        {
            await Task.Delay(CreateDelay, cancellationToken);
        }

        (HttpStatusCode status, string text) = Replies.TryGetValue($"{request.Method} {path}", out var reply) ? reply : (HttpStatusCode.OK, "{}");
        return new HttpResponseMessage(status) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
    }
}
