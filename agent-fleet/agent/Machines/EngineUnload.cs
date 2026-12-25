using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;

namespace AgentFleet;

/// <summary>What came of asking a one-model engine to unload its model.</summary>
internal enum EngineUnloadOutcome
{
    /// <summary>The model was unloaded.</summary>
    Unloaded,

    /// <summary>No model was loaded.</summary>
    NothingLoaded,

    /// <summary>Nothing listens at the address: the engine is not running, so it holds nothing.</summary>
    NotRunning,

    /// <summary>A request is running or waiting, or the model is being loaded, so the model stays for now.</summary>
    Busy,

    /// <summary>Anything else: no answer, a refusal, an error, or an answer that does not say the model is gone.</summary>
    Failed
}

/// <summary>The answer to an unload request.</summary>
/// <param name="Outcome">What came of it.</param>
/// <param name="Why">Why the model may still be loaded, in words that can follow a colon, without the last full stop. No address or key is in it.</param>
/// <param name="MayPass">True for a failure that can be over in a moment, such as that of an engine that is just starting: asking again soon makes sense.</param>
internal readonly record struct EngineUnload(EngineUnloadOutcome Outcome, string Why = "", bool MayPass = false)
{
    /// <summary>True when the engine certainly holds no graphics memory for a model now.</summary>
    public bool CardIsFree => Outcome is EngineUnloadOutcome.Unloaded or EngineUnloadOutcome.NothingLoaded or EngineUnloadOutcome.NotRunning;

    /// <summary>The answer of an engine that is at work.</summary>
    public static EngineUnload Busy { get; } = new(EngineUnloadOutcome.Busy, "it is answering a request");

    /// <summary>The answer when it is not certain that the model is gone.</summary>
    /// <param name="why">Why, in words that can follow a colon.</param>
    public static EngineUnload Failed(string why) => new(EngineUnloadOutcome.Failed, why);
}

/// <summary>
/// Asks a Strata or Junie Local server to give its memory back (POST /v1/unload, with the key when there is one). The server refuses with
/// 409 while a request runs, and loads the model again on its next request. Works the same for a server on another computer.
/// </summary>
internal static class EngineUnloadRequest
{
    private static readonly EngineUnload NotConfirmed = EngineUnload.Failed("it did not confirm that its model is unloaded");

    /// <summary>Sends the request and says what came of it. Throws only when the caller cancels.</summary>
    /// <param name="client">The client to send it through.</param>
    /// <param name="api">The engine's kind: Strata or Junie Local.</param>
    /// <param name="root">The server's root address.</param>
    /// <param name="timeout">How long the answer may take.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public static async Task<EngineUnload> SendAsync(HttpClient client, string? api, Uri root, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        try
        {
            using HttpRequestMessage request = NodeApi.WithKey(new HttpRequestMessage(HttpMethod.Post, new Uri(root, "v1/unload")), api);
            if (NodeApi.IsStrata(api))
            {
                request.Content = JsonContent.Create(new { });
            }

            using HttpResponseMessage response = await client.SendAsync(request, limit.Token);
            int status = (int)response.StatusCode;
            return response.StatusCode switch
            {
                _ when response.IsSuccessStatusCode => Read(api, await response.Content.ReadAsStringAsync(limit.Token)),
                HttpStatusCode.Conflict => EngineUnload.Busy,
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                    EngineUnload.Failed($"it refused the key (HTTP {status}). {NodeApi.KeyAdvice(api).TrimEnd('.')}"),
                _ => EngineUnload.Failed($"it answered with HTTP {status}")
            };
        }
        catch (HttpRequestException exception) when (IsRefusedConnection(exception))
        {
            return new EngineUnload(EngineUnloadOutcome.NotRunning);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return EngineUnload.Failed($"it did not answer within {timeout.TotalSeconds:0.#} seconds");
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            return EngineUnload.Failed("it could not be reached");
        }
    }

    /// <summary>True when the computer answered that nothing listens at the address: the server is not running.</summary>
    /// <param name="exception">The error the request ended with.</param>
    public static bool IsRefusedConnection(HttpRequestException exception) =>
        exception.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionRefused };

    // Only a clear statement counts as a yes: an answer that cannot be read may come from a server that kept its model.
    private static EngineUnload Read(string? api, string body)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return NotConfirmed;
            }

            string? word = root.TryGetProperty("status", out JsonElement status) && status.ValueKind == JsonValueKind.String ? status.GetString() : null;
            return NodeApi.IsStrata(api) ? ReadStrata(root, word) : ReadJunie(word);
        }
        catch (JsonException)
        {
            return NotConfirmed;
        }
    }

    // A Strata that cannot unload also answers with 200, and says "unsupported" with the model still loaded.
    private static EngineUnload ReadStrata(JsonElement root, string? word)
    {
        JsonValueKind loaded = root.TryGetProperty("loaded", out JsonElement value) ? value.ValueKind : JsonValueKind.Undefined;
        return word switch
        {
            _ when loaded == JsonValueKind.True => NotConfirmed,
            "not loaded" => new EngineUnload(EngineUnloadOutcome.NothingLoaded),
            "unloaded" => new EngineUnload(EngineUnloadOutcome.Unloaded),
            _ when loaded == JsonValueKind.False => new EngineUnload(EngineUnloadOutcome.Unloaded),
            _ => NotConfirmed
        };
    }

    private static EngineUnload ReadJunie(string? word) => word switch
    {
        "no_model_loaded" => new EngineUnload(EngineUnloadOutcome.NothingLoaded),
        "success" or "unloaded" => new EngineUnload(EngineUnloadOutcome.Unloaded),
        _ => NotConfirmed
    };
}
