using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace AgentFleet.Tests;

/// <summary>
/// A stand-in for one computer that runs a Strata server, a Junie Local gateway, a Magnitude and an Ollama on the same graphics card. Each
/// loads its model when it is asked a question and gives it back when it is asked to; <see cref="BothOnCard"/> says whether two were ever
/// loaded together, which is what the graphics-card guard must prevent. Strata is on any port that none of the others has.
/// </summary>
internal sealed class FakeCardComputer : HttpMessageHandler
{
    /// <summary>The host name of the computer.</summary>
    public const string Host = "worker-a.example.test";

    /// <summary>Strata's address, as a machine has it in the config.</summary>
    public const string StrataAddress = "http://worker-a.example.test:8080/v1";

    /// <summary>The Ollama's address, as a machine has it in the config.</summary>
    public const string OllamaMachine = "http://worker-a.example.test:11434/v1";

    /// <summary>Junie Local's address, as a machine has it in the config.</summary>
    public const string JunieAddress = "http://worker-a.example.test:19239/v1";

    /// <summary>Magnitude's address, as a machine has it in the config.</summary>
    public const string MagnitudeAddress = "http://worker-a.example.test:10100/inference/v1";

    private const int JuniePort = 19239;
    private const int MagnitudePort = 10100;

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

    /// <summary>Whether Junie Local's model is loaded.</summary>
    public bool JunieLoaded { get; set; }

    /// <summary>Whether Magnitude's model is loaded.</summary>
    public bool MagnitudeLoaded { get; set; }

    /// <summary>How many unload requests Junie Local turns away as busy before it accepts one.</summary>
    public int JunieBusyUnloads { get; set; }

    /// <summary>Junie Local's answer to an unload request in place of its own; null for its own.</summary>
    public Func<HttpResponseMessage>? JunieUnloadReply { get; set; }

    /// <summary>The documents Junie Local's status answers with, one per read; then, and when there is none, it has no status.</summary>
    public Queue<string> JunieStatus { get; } = new();

    /// <summary>The error a connection to Junie Local fails with; null when it runs.</summary>
    public SocketError? JunieDown { get; set; }

    /// <summary>The error a connection to Magnitude fails with; null when it runs.</summary>
    public SocketError? MagnitudeDown { get; set; }

    /// <summary>True once two were loaded at the same time.</summary>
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

    /// <summary>Runs before a one-model engine answers a question, with the question already on its way and its port given.</summary>
    public Func<int, Task>? DuringEngineChat { get; set; }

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

    /// <summary>What a reading of the graphics memory gives; null when the memory is never read.</summary>
    public Func<CardMemoryReading>? Memory { get; set; }

    /// <summary>A guard that asks this computer, with waits that take no time, and knows the given machines.</summary>
    /// <param name="machines">The machines of the fleet; none: the guard knows of no engine.</param>
    public GraphicsCardGuard Guard(params FleetNodeDefinition[] machines)
    {
        var guard = new GraphicsCardGuard(() => new HttpClient(this, disposeHandler: false), pause: (_, _) => Task.CompletedTask)
        {
            ReadMemory = Memory is null ? null : _ => Task.FromResult(Memory())
        };
        guard.UseMachines(machines);
        return guard;
    }

    /// <summary>The Strata machine of the config.</summary>
    /// <param name="address">Its address.</param>
    public static FleetNodeDefinition Strata(string address = StrataAddress) =>
        new("fast", new Uri(address), Model, "worker", FleetTiers.Standard, false, false, Api: NodeApi.Strata);

    /// <summary>The Junie Local machine of the config, on the same computer.</summary>
    /// <param name="address">Its address.</param>
    public static FleetNodeDefinition Junie(string address = JunieAddress) => Strata(address) with { Name = "junie", Api = NodeApi.Junie };

    /// <summary>The Magnitude machine of the config, on the same computer.</summary>
    /// <param name="address">Its address.</param>
    public static FleetNodeDefinition Magnitude(string address = MagnitudeAddress) => Strata(address) with { Name = "magnitude", Api = NodeApi.Magnitude };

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

        if (address.AbsolutePath.EndsWith("/chat/completions", StringComparison.Ordinal) && DuringEngineChat is { } duringEngine)
        {
            await duringEngine(address.Port);
        }

        lock (_gate)
        {
            HttpResponseMessage reply = address.Port switch
            {
                NodeApi.OllamaPort => AskOllama(address.AbsolutePath, body),
                JuniePort => AskJunie(address.AbsolutePath),
                MagnitudePort => AskMagnitude(address.AbsolutePath),
                _ => AskStrata(request, address.AbsolutePath, body)
            };
            BothOnCard |= new[] { StrataLoaded, OllamaLoaded, JunieLoaded, MagnitudeLoaded }.Count(loaded => loaded) > 1;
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

    private HttpResponseMessage AskJunie(string path)
    {
        ThrowWhenDown(JunieDown);
        switch (path)
        {
            case "/v1/models":
                return TestDoubles.JsonReply($"{{\"object\":\"list\",\"data\":[{{\"id\":\"{Model}\"}}]}}");
            case "/v1/status":
                return JunieStatus.TryDequeue(out string? status) ? TestDoubles.JsonReply(status) : TestDoubles.JsonReply("{}", HttpStatusCode.NotFound);
            case "/v1/unload" when JunieUnloadReply is { } reply:
                return reply();
            case "/v1/unload" when JunieBusyUnloads > 0:
                JunieBusyUnloads--;
                return TestDoubles.JsonReply("{\"detail\":\"Inference requests are still in progress\"}", HttpStatusCode.Conflict);
            case "/v1/unload":
                string word = JunieLoaded ? "success" : "no_model_loaded";
                JunieLoaded = false;
                return TestDoubles.JsonReply($"{{\"status\":\"{word}\"}}");
            default:
                JunieLoaded = true;
                return TestDoubles.JsonReply(Completion);
        }
    }

    private HttpResponseMessage AskMagnitude(string path)
    {
        ThrowWhenDown(MagnitudeDown);
        if (path.EndsWith("/models", StringComparison.Ordinal))
        {
            return TestDoubles.JsonReply("{\"object\":\"list\",\"data\":[]}");
        }

        MagnitudeLoaded = true;
        return TestDoubles.JsonReply(Completion);
    }

    private static void ThrowWhenDown(SocketError? error)
    {
        if (error is { } down)
        {
            throw new HttpRequestException("No connection could be made.", new SocketException((int)down));
        }
    }

    private HttpResponseMessage AskStrata(HttpRequestMessage request, string path, string body)
    {
        ThrowWhenDown(StrataDown);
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
