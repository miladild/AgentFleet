using System.Net;
using System.Text.Json;

namespace AgentFleet.Tests;

/// <summary>
/// A stand-in for the Ollama beside a one-model engine, as the graphics-card guard meets it: it lists the loaded models with the
/// graphics memory each holds (api/ps), unloads a model when asked with keep_alive 0 (or does not, when the test says it will not
/// leave), and records every call. Nothing in the tests ever reaches a real Ollama.
/// </summary>
internal sealed class FakeCardOllama : HttpMessageHandler
{
    /// <summary>One gigabyte, for the sizes the tests give.</summary>
    public const long Gigabyte = 1024L * 1024 * 1024;

    private readonly object _gate = new();

    /// <summary>The models that are loaded, each with the graphics memory it holds in bytes (0 for a model on the processor alone).</summary>
    public List<(string Name, long Vram)> Loaded { get; } = [];

    /// <summary>False to keep every model loaded however it is asked to leave.</summary>
    public bool WillUnload { get; init; } = true;

    /// <summary>True to refuse every connection, as when Ollama is not running.</summary>
    public bool Unreachable { get; init; }

    /// <summary>True to let every request run into its time limit, as behind a firewall that drops it.</summary>
    public bool TimesOut { get; set; }

    /// <summary>The status the list answers with.</summary>
    public HttpStatusCode ListStatus { get; set; } = HttpStatusCode.OK;

    /// <summary>How many times the list was asked for.</summary>
    public int Reads { get; private set; }

    /// <summary>Each unload that was asked for, as "name keep_alive n".</summary>
    public List<string> Unloads { get; } = [];

    /// <summary>The names the model list (api/tags) answers with.</summary>
    public List<string> Installed { get; } = [];

    /// <summary>The address of each request that was made, oldest first (nothing is recorded for an unreachable server).</summary>
    public List<Uri> Requested { get; } = [];

    /// <inheritdoc/>
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (Unreachable)
        {
            throw new HttpRequestException("No connection could be made.");
        }

        if (TimesOut)
        {
            throw new TaskCanceledException("The time limit was reached.");
        }

        lock (_gate)
        {
            Requested.Add(request.RequestUri!);
        }

        string path = request.RequestUri!.AbsolutePath;
        if (request.Method == HttpMethod.Get && path == "/api/tags")
        {
            lock (_gate)
            {
                return TestDoubles.JsonReply(JsonSerializer.Serialize(new { models = Installed.Select(name => new { name }).ToArray() }));
            }
        }

        if (request.Method == HttpMethod.Get && path == "/api/ps")
        {
            lock (_gate)
            {
                Reads++;
                if (ListStatus != HttpStatusCode.OK)
                {
                    return TestDoubles.JsonReply("{}", ListStatus);
                }

                var models = Loaded.Select(model => new { name = model.Name, size = model.Vram + Gigabyte, size_vram = model.Vram }).ToArray();
                return TestDoubles.JsonReply(JsonSerializer.Serialize(new { models }));
            }
        }

        if (request.Method == HttpMethod.Post && path == "/api/generate")
        {
            using JsonDocument body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            string model = body.RootElement.GetProperty("model").GetString()!;
            int keepAlive = body.RootElement.GetProperty("keep_alive").GetInt32();
            lock (_gate)
            {
                Unloads.Add($"{model} keep_alive {keepAlive}");
                if (WillUnload)
                {
                    Loaded.RemoveAll(loaded => loaded.Name == model);
                }
            }

            return TestDoubles.JsonReply("{\"done\":true}");
        }

        return TestDoubles.JsonReply("{}", HttpStatusCode.NotFound);
    }

    /// <summary>A guard that asks this fake, with waits that take no time.</summary>
    /// <param name="clock">The clock a clear answer is kept on. Not set: the system clock.</param>
    public GraphicsCardGuard Guard(TimeProvider? clock = null) =>
        new(() => new HttpClient(this, disposeHandler: false), clock, (_, _) => Task.CompletedTask);
}
