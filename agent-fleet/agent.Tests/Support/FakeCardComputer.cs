using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace AgentFleet.Tests;

/// <summary>
/// A stand-in for one computer that runs a Strata server and an Ollama on the same graphics card. Each loads its model when it is asked a
/// question and gives it back when it is asked to; <see cref="BothOnCard"/> says whether the two were ever loaded together, which is what
/// the graphics-card guard must prevent. Strata is on any port but Ollama's own.
/// </summary>
internal sealed class FakeCardComputer : HttpMessageHandler
{
    /// <summary>The host name of the computer.</summary>
    public const string Host = "worker-a.example.test";

    /// <summary>Strata's address, as a machine has it in the config.</summary>
    public const string StrataAddress = "http://worker-a.example.test:8080/v1";

    /// <summary>The Ollama's address, as a machine has it in the config.</summary>
    public const string OllamaMachine = "http://worker-a.example.test:11434/v1";

    /// <summary>The id Strata lists its one model under.</summary>
    public const string Model = "strata-model-a";

    /// <summary>The model the Ollama has.</summary>
    public const string OllamaModel = "small-model:latest";

    private const string Completion = "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"OK\"},\"finish_reason\":\"stop\"}]}";
    private const string OllamaAnswer = "{\"model\":\"small-model:latest\",\"message\":{\"role\":\"assistant\",\"content\":\"OK\"},\"done\":true,\"done_reason\":\"stop\"}";

    private readonly object _gate = new();

    /// <summary>Whether Strata's model is loaded.</summary>
    public bool StrataLoaded { get; set; }

    /// <summary>Whether the Ollama's model is loaded, in graphics memory.</summary>
    public bool OllamaLoaded { get; set; }

    /// <summary>True once both were loaded at the same time.</summary>
    public bool BothOnCard { get; private set; }

    /// <summary>How many unload requests Strata turns away as busy before it accepts one.</summary>
    public int BusyUnloads { get; set; }

    /// <summary>Strata's answer to an unload request in place of its own; null for its own.</summary>
    public Func<HttpResponseMessage>? UnloadReply { get; set; }

    /// <summary>The error a connection to Strata fails with; null when it runs.</summary>
    public SocketError? StrataDown { get; set; }

    /// <summary>How many chat requests Strata turns away with 503 before it answers one.</summary>
    public int ChatsTurnedAway { get; set; }

    /// <summary>The status document in place of Strata's own; null for its own.</summary>
    public string? Status { get; set; }

    /// <summary>True when Strata's model list is empty, as while its engine has stopped by itself.</summary>
    public bool ListsNothing { get; set; }

    /// <summary>Runs before the Ollama answers a question, with the question already on its way.</summary>
    public Func<Task>? DuringOllamaChat { get; set; }

    /// <summary>Every request in order, as "port path".</summary>
    public List<string> Seen { get; } = [];

    /// <summary>The Authorization header and the content type of each unload request.</summary>
    public List<(string? Authorization, string? ContentType)> UnloadHeaders { get; } = [];

    /// <summary>The bodies of the chat requests Strata got.</summary>
    public List<string> StrataQuestions { get; } = [];

    /// <summary>How many times a request like this was made.</summary>
    /// <param name="request">The request, as "port path".</param>
    public int Count(string request)
    {
        lock (_gate)
        {
            return Seen.Count(seen => seen == request);
        }
    }

    /// <summary>A guard that asks this computer, with waits that take no time, and knows the given machines.</summary>
    /// <param name="machines">The machines of the fleet; none: the guard knows of no Strata.</param>
    public GraphicsCardGuard Guard(params FleetNodeDefinition[] machines)
    {
        var guard = new GraphicsCardGuard(() => new HttpClient(this, disposeHandler: false), pause: (_, _) => Task.CompletedTask);
        guard.UseMachines(machines);
        return guard;
    }

    /// <summary>The Strata machine of the config.</summary>
    /// <param name="address">Its address.</param>
    public static FleetNodeDefinition Strata(string address = StrataAddress) =>
        new("fast", new Uri(address), Model, "worker", FleetTiers.Standard, false, false, Api: NodeApi.Strata);

    /// <summary>The Ollama machine of the config, on the same computer.</summary>
    /// <param name="address">Its address.</param>
    public static FleetNodeDefinition Ollama(string address = OllamaMachine) =>
        new("small", new Uri(address), OllamaModel, "worker", FleetTiers.Standard, false, false);

    /// <inheritdoc/>
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Uri address = request.RequestUri!;
        string body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        bool ollama = address.Port == NodeApi.OllamaPort;
        lock (_gate)
        {
            Seen.Add($"{address.Port} {address.AbsolutePath}");
        }

        if (ollama && address.AbsolutePath == "/api/chat" && DuringOllamaChat is { } during)
        {
            await during();
        }

        lock (_gate)
        {
            HttpResponseMessage reply = ollama ? AskOllama(address.AbsolutePath, body) : AskStrata(request, address.AbsolutePath, body);
            BothOnCard |= StrataLoaded && OllamaLoaded;
            return reply;
        }
    }

    private HttpResponseMessage AskOllama(string path, string body)
    {
        switch (path)
        {
            case "/api/tags":
                return TestDoubles.JsonReply($"{{\"models\":[{{\"name\":\"{OllamaModel}\"}}]}}");
            case "/api/show":
                return TestDoubles.JsonReply("{}");
            case "/api/ps":
                return TestDoubles.JsonReply(OllamaLoaded
                    ? $"{{\"models\":[{{\"name\":\"{OllamaModel}\",\"size\":4000000000,\"size_vram\":4000000000}}]}}"
                    : "{\"models\":[]}");
            case "/api/generate" when body.Contains("\"keep_alive\":0", StringComparison.Ordinal):
                OllamaLoaded = false;
                return TestDoubles.JsonReply("{\"done\":true}");
            default:
                OllamaLoaded = true;
                return TestDoubles.JsonReply(path.StartsWith("/v1", StringComparison.Ordinal) ? Completion : OllamaAnswer);
        }
    }

    private HttpResponseMessage AskStrata(HttpRequestMessage request, string path, string body)
    {
        if (StrataDown is { } error)
        {
            throw new HttpRequestException("No connection could be made.", new SocketException((int)error));
        }

        switch (path)
        {
            case "/v1/models":
                return TestDoubles.JsonReply(ListsNothing ? "{\"object\":\"list\",\"data\":[]}" : $"{{\"object\":\"list\",\"data\":[{{\"id\":\"{Model}\"}}]}}");
            case "/v1/status":
                return TestDoubles.JsonReply(Status ?? StatusJson(StrataLoaded));
            case "/v1/unload":
                UnloadHeaders.Add((request.Headers.Authorization?.ToString(), request.Content?.Headers.ContentType?.MediaType));
                if (UnloadReply is { } reply)
                {
                    return reply();
                }

                if (BusyUnloads > 0)
                {
                    BusyUnloads--;
                    return TestDoubles.JsonReply("{\"error\":{\"type\":\"model_busy\",\"message\":\"a request is running or queued\"}}", HttpStatusCode.Conflict);
                }

                string word = StrataLoaded ? "unloaded" : "not loaded";
                StrataLoaded = false;
                return TestDoubles.JsonReply($"{{\"status\":\"{word}\",\"service\":\"strata\",\"loaded\":false}}");
            default:
                if (ChatsTurnedAway > 0)
                {
                    ChatsTurnedAway--;
                    HttpResponseMessage busy = TestDoubles.JsonReply("{\"error\":{\"message\":\"the GPU is in use\"}}", HttpStatusCode.ServiceUnavailable);
                    busy.Headers.TryAddWithoutValidation("Retry-After", "1");
                    return busy;
                }

                StrataQuestions.Add(body);
                StrataLoaded = true;
                return TestDoubles.JsonReply(Completion);
        }
    }

    /// <summary>A status document with the fields of the real one that the fleet reads.</summary>
    /// <param name="loaded">Whether the model is loaded.</param>
    /// <param name="inFlight">The requests running and waiting.</param>
    public static string StatusJson(bool loaded, int inFlight = 0) =>
        JsonSerializer.Serialize(new
        {
            service = "strata",
            model = Model,
            loaded,
            auto_load = true,
            cache_max_tokens = 65536,
            concurrency = new { serving = 1 },
            activity = new { in_flight = inFlight },
            machine = new { gpu = new { used_mib = 10000, total_mib = 16000 } }
        });
}
