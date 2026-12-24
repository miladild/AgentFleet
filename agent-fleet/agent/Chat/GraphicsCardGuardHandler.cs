using System.Net;
using System.Net.Http.Json;

namespace AgentFleet;

/// <summary>
/// Runs the graphics-card guard before a chat request goes to a one-model engine (Junie Local, Magnitude, Strata), the request that makes
/// the engine load its model. If another model on the same computer cannot be cleared off the card, the request is not sent: the
/// handler answers it with 409 and the reason, in the form the OpenAI client reads as an error message. Every other request passes.
/// </summary>
/// <param name="guard">The guard that clears the card.</param>
/// <param name="inner">The handler the request goes on to.</param>
/// <param name="logger">Where an unload is logged.</param>
internal sealed class GraphicsCardGuardHandler(GraphicsCardGuard guard, HttpMessageHandler inner, ILogger logger) : DelegatingHandler(inner)
{
    /// <inheritdoc/>
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method == HttpMethod.Post && request.RequestUri is { } address &&
            address.AbsolutePath.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
        {
            using CardLease lease = await guard.ForEngineAsync(address, cancellationToken);
            CardVerdict verdict = lease.Verdict;
            if (verdict.Unloaded.Count > 0)
            {
                logger.LogWarning("Unloaded {Models} on the same computer so that the engine has the graphics card to itself.",
                    string.Join(", ", verdict.Unloaded));
            }

            if (!verdict.Clear)
            {
                // A lab job that has the card is no fault, and it can last for hours.
                logger.Log(verdict.HeldByLabJob ? LogLevel.Information : LogLevel.Error, "Not sending the request to the engine: {Reason}", verdict.Reason);
                return new HttpResponseMessage(HttpStatusCode.Conflict)
                {
                    RequestMessage = request,
                    Content = JsonContent.Create(new { error = new { message = verdict.Reason, type = "graphics_card_busy" } })
                };
            }

            // The lease is held until the answer starts, so that no other server loads a model while the engine takes the request.
            return await base.SendAsync(request, cancellationToken);
        }

        return await base.SendAsync(request, cancellationToken);
    }
}
