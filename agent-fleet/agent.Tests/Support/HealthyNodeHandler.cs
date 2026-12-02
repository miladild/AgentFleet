using System.Net;
using System.Text;

namespace AgentFleet.Tests;

/// <summary>
/// A machine that answers every request as healthy: its model list names the given model and every chat request gets "OK".
/// A request that the refuse function answers with a status gets that status and no body.
/// </summary>
internal sealed class HealthyNodeHandler(string model = "m:latest", Func<HttpRequestMessage, HttpStatusCode?>? refuse = null) : HttpMessageHandler
{
    /// <inheritdoc />
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(Reply(request, model, refuse));

    /// <summary>
    /// Builds the reply a healthy machine gives: a probe lists the model, and a chat request answers "OK".
    /// </summary>
    /// <param name="request">The request being answered.</param>
    /// <param name="model">The model the machine lists.</param>
    /// <param name="refuse">Returns the status to answer the request with, or null to answer it as healthy.</param>
    /// <returns>The reply.</returns>
    public static HttpResponseMessage Reply(HttpRequestMessage request, string model = "m:latest", Func<HttpRequestMessage, HttpStatusCode?>? refuse = null)
    {
        if (refuse?.Invoke(request) is { } status)
        {
            return new HttpResponseMessage(status);
        }

        string body = request.Method == HttpMethod.Post
            ? "{\"choices\":[{\"message\":{\"content\":\"OK\"},\"finish_reason\":\"stop\"}]}"
            : $"{{\"models\":[{{\"name\":\"{model}\"}}]}}";
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
    }
}
