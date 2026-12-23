using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;

namespace AgentFleet;

/// <summary>What came of asking a Strata server to unload its model.</summary>
internal enum StrataUnloadOutcome
{
    /// <summary>The model was unloaded.</summary>
    Unloaded,

    /// <summary>No model was loaded.</summary>
    NothingLoaded,

    /// <summary>Nothing listens at the address: the server is not running, so it holds nothing.</summary>
    NotRunning,

    /// <summary>A request is running or waiting (or the model is being loaded for one), so the model stays.</summary>
    Busy,

    /// <summary>The server asks for a key the fleet does not have.</summary>
    RefusedKey,

    /// <summary>The server answered, but did not say that the model is gone.</summary>
    NotConfirmed,

    /// <summary>The server answered with another error.</summary>
    Error,

    /// <summary>No answer came in time, or the connection failed.</summary>
    NoAnswer
}

/// <summary>The answer to an unload request.</summary>
/// <param name="Outcome">What came of it.</param>
/// <param name="Status">The HTTP status, or 0 when there was no answer.</param>
internal readonly record struct StrataUnload(StrataUnloadOutcome Outcome, int Status = 0)
{
    /// <summary>True when the server certainly holds no graphics memory for a model now.</summary>
    public bool CardIsFree => Outcome is StrataUnloadOutcome.Unloaded or StrataUnloadOutcome.NothingLoaded or StrataUnloadOutcome.NotRunning;
}

/// <summary>
/// Asks a Strata server to give its memory back (POST /v1/unload, a JSON body and the key when there is one). The server ends its
/// engine process, answers {"status": "unloaded" | "not loaded", "loaded": false, ...}, refuses with 409 while a request runs, and loads the
/// model again on its next request. Works the same for a server on another computer.
/// </summary>
internal static class StrataControl
{
    /// <summary>Sends the request and says what came of it. Throws only when the caller cancels.</summary>
    /// <param name="client">The client to send it through.</param>
    /// <param name="root">The server's root address.</param>
    /// <param name="timeout">How long the answer may take.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public static async Task<StrataUnload> UnloadAsync(HttpClient client, Uri root, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        try
        {
            using HttpRequestMessage request = NodeApi.WithKey(
                new HttpRequestMessage(HttpMethod.Post, new Uri(root, "v1/unload")) { Content = JsonContent.Create(new { }) }, NodeApi.Strata);
            using HttpResponseMessage response = await client.SendAsync(request, limit.Token);
            int status = (int)response.StatusCode;
            StrataUnloadOutcome outcome = response.StatusCode switch
            {
                _ when response.IsSuccessStatusCode => Read(await response.Content.ReadAsStringAsync(limit.Token)),
                HttpStatusCode.Conflict => StrataUnloadOutcome.Busy,
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => StrataUnloadOutcome.RefusedKey,
                _ => StrataUnloadOutcome.Error
            };
            return new StrataUnload(outcome, status);
        }
        catch (HttpRequestException exception) when (exception.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionRefused })
        {
            return new StrataUnload(StrataUnloadOutcome.NotRunning);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException ||
                                          exception is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return new StrataUnload(StrataUnloadOutcome.NoAnswer);
        }
    }

    // A server that cannot unload also answers with 200, and says "unsupported" with the model still loaded: only a clear statement counts.
    private static StrataUnloadOutcome Read(string body)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return StrataUnloadOutcome.NotConfirmed;
            }

            string? word = root.TryGetProperty("status", out JsonElement status) && status.ValueKind == JsonValueKind.String ? status.GetString() : null;
            JsonValueKind loaded = root.TryGetProperty("loaded", out JsonElement value) ? value.ValueKind : JsonValueKind.Undefined;
            return word switch
            {
                _ when loaded == JsonValueKind.True => StrataUnloadOutcome.NotConfirmed,
                "not loaded" => StrataUnloadOutcome.NothingLoaded,
                "unloaded" => StrataUnloadOutcome.Unloaded,
                _ when loaded == JsonValueKind.False => StrataUnloadOutcome.Unloaded,
                _ => StrataUnloadOutcome.NotConfirmed
            };
        }
        catch (JsonException)
        {
            return StrataUnloadOutcome.NotConfirmed;
        }
    }
}
