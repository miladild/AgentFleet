using System.Net;

namespace AgentFleet.Tests;

/// <summary>
/// An HTTP client factory for the fake machines. Each client it creates gets a handler from the given function, with the
/// timeout and handler ownership the test needs.
/// </summary>
internal sealed class TestHttpClientFactory(Func<HttpMessageHandler> handler, bool infiniteTimeout = true, bool disposeHandler = true) : IHttpClientFactory
{
    /// <summary>
    /// Creates a factory whose clients all share one handler instance. The clients do not dispose that handler.
    /// </summary>
    /// <param name="handler">The handler every client sends its requests through.</param>
    /// <param name="infiniteTimeout">Whether the clients wait without a time limit.</param>
    /// <returns>The factory.</returns>
    public static TestHttpClientFactory Shared(HttpMessageHandler handler, bool infiniteTimeout = true) =>
        new(() => handler, infiniteTimeout, disposeHandler: false);

    /// <summary>
    /// Creates a factory whose machines answer every probe and chat request as healthy, unless the refuse function gives a
    /// status for a request.
    /// </summary>
    /// <param name="model">The model the machine lists.</param>
    /// <param name="refuse">Returns the status to answer a request with, or null to answer it as healthy.</param>
    /// <returns>The factory.</returns>
    public static TestHttpClientFactory Healthy(string model = "m:latest", Func<HttpRequestMessage, HttpStatusCode?>? refuse = null) =>
        new(() => new HealthyNodeHandler(model, refuse));

    /// <summary>
    /// Creates a client with a handler from the factory's function.
    /// </summary>
    /// <param name="name">The client name, which the fakes ignore.</param>
    /// <returns>The new client.</returns>
    public HttpClient CreateClient(string name)
    {
        var client = new HttpClient(handler(), disposeHandler);
        if (infiniteTimeout)
        {
            client.Timeout = Timeout.InfiniteTimeSpan;
        }

        return client;
    }
}
