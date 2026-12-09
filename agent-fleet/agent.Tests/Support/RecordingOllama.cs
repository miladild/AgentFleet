using System.Net;
using System.Text.Json;

namespace AgentFleet.Tests;

/// <summary>
/// A fake Ollama machine that records every request and answers by path. Unknown paths get an empty object. The
/// loaded-model list can instead answer from a sequence, the chat reply can carry a status, and a chat request can cancel a
/// token source to show a cancellation mid-request.
/// </summary>
internal sealed class RecordingOllama : HttpMessageHandler
{
    private int _psCalls;

    /// <summary>One request as the machine saw it.</summary>
    internal sealed record Request(HttpMethod Method, string Path, string Body);

    /// <summary>Every request in arrival order; added under a lock on the list itself.</summary>
    public List<Request> Requests { get; } = [];

    /// <summary>A snapshot of the requested paths, in arrival order.</summary>
    public IReadOnlyList<string> Paths
    {
        get
        {
            lock (Requests)
            {
                return Requests.Select(request => request.Path).ToArray();
            }
        }
    }

    /// <summary>The JSON reply for each path; a path not listed gets "{}".</summary>
    public Dictionary<string, string> Replies { get; init; } = [];

    /// <summary>When set, /api/ps answers with these in order and the last one repeats.</summary>
    public List<string>? PsReplies { get; set; }

    /// <summary>The status of the /api/chat reply.</summary>
    public HttpStatusCode ChatStatus { get; set; } = HttpStatusCode.OK;

    /// <summary>When set, a chat request cancels this source and then waits, so the caller sees a cancellation.</summary>
    public CancellationTokenSource? CancelOnChat { get; set; }

    /// <summary>When true, every reply body ends with a newline, as some Ollama builds send it.</summary>
    public bool NewlineAfterJson { get; init; }

    /// <summary>How many unload requests (a generate call with keep_alive 0) the machine received.</summary>
    public int UnloadCount => Requests.Count(seen => seen.Method == HttpMethod.Post && seen.Path == "/api/generate" && IsUnload(seen.Body));

    /// <summary>Whether a generate body asks Ollama to unload the model at once.</summary>
    public static bool IsUnload(string body) =>
        JsonDocument.Parse(body).RootElement.TryGetProperty("keep_alive", out JsonElement keepAlive) &&
        keepAlive.ValueKind == JsonValueKind.Number && keepAlive.GetInt32() == 0;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        string path = request.RequestUri!.AbsolutePath;
        lock (Requests)
        {
            Requests.Add(new Request(request.Method, path, body));
        }

        HttpStatusCode status = HttpStatusCode.OK;
        string json;
        if (path == "/api/ps" && PsReplies is { Count: > 0 })
        {
            int index = Math.Min(Interlocked.Increment(ref _psCalls) - 1, PsReplies.Count - 1);
            json = PsReplies[index];
        }
        else
        {
            json = Replies.TryGetValue(path, out string? reply) ? reply : "{}";
        }

        if (path == "/api/chat")
        {
            if (CancelOnChat is not null)
            {
                CancelOnChat.Cancel();
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            status = ChatStatus;
        }

        return TestDoubles.JsonReply(NewlineAfterJson ? json + "\n" : json, status);
    }
}
