using System.Net;
using System.Text;

namespace AgentFleet.Tests;

/// <summary>
/// A fake HTTP handler that answers every request with what the reply function returns, and keeps the address of each request.
/// It is the one stand-in for a machine that answers the same way whatever it is asked, or by a rule the test writes as a function.
/// </summary>
/// <param name="reply">Builds the answer to one request; it runs once per request, so each call can return a new message.</param>
/// <param name="recordBodies">When true, the text of each request body is also kept in <see cref="Bodies"/>.</param>
internal sealed class ReplyHandler(Func<HttpRequestMessage, HttpResponseMessage> reply, bool recordBodies = false) : HttpMessageHandler
{
    /// <summary>The address of each request, oldest first.</summary>
    public List<Uri?> Requests { get; } = [];

    /// <summary>The body text of each request, oldest first (empty for a request without a body); only filled when bodies are recorded.</summary>
    public List<string> Bodies { get; } = [];

    /// <summary>How many requests the handler has answered.</summary>
    public int Calls => Requests.Count;

    /// <summary>A handler that answers every request with the same body text, 200 by default.</summary>
    /// <param name="body">The body text of every answer.</param>
    /// <param name="mediaType">The media type of every answer.</param>
    /// <param name="status">The status of every answer.</param>
    /// <returns>The handler.</returns>
    public static ReplyHandler Fixed(string body = "{}", string mediaType = "application/json", HttpStatusCode status = HttpStatusCode.OK) =>
        new(_ => Response(body, mediaType, status));

    /// <summary>Builds an answer with a UTF-8 text body.</summary>
    /// <param name="body">The body text.</param>
    /// <param name="mediaType">The media type of the body.</param>
    /// <param name="status">The status of the answer.</param>
    /// <returns>A new response message.</returns>
    public static HttpResponseMessage Response(string body, string mediaType = "application/json", HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, mediaType) };

    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string? body = recordBodies && request.Content is not null ? await request.Content.ReadAsStringAsync(cancellationToken) : null;
        lock (Requests)
        {
            Requests.Add(request.RequestUri);
            if (recordBodies)
            {
                Bodies.Add(body ?? string.Empty);
            }
        }

        return reply(request);
    }
}
