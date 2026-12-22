using System.Net;

namespace AgentFleet.Tests;

/// <summary>
/// How each engine is turned off: Ollama unloads only the loaded models it was given, Junie Local is asked through its gateway's own
/// unload request with its key, Magnitude is stopped with its own program on this computer only, and an OpenAI-compatible server is
/// left as it is. Every failure comes back as a sentence, never as an exception, and names no address.
/// </summary>
[Collection(JunieEnvironment.Collection)]
public sealed class EngineControlTests : IDisposable
{
    private static readonly Uri HubOllama = new("http://127.0.0.1:11434/");
    private static readonly Uri HubJunie = new("http://127.0.0.1:19239/");
    private static readonly Uri RemoteJunie = new("http://worker-a.example.test:19239/");

    private readonly JunieEnvironment _environment = new();

    public void Dispose() => _environment.Dispose();

    // An engine's API as the control meets it: a reply per path, every request recorded.
    private sealed class FakeEngine : HttpMessageHandler
    {
        private readonly object _gate = new();

        public Dictionary<string, Func<HttpResponseMessage>> Replies { get; } = new(StringComparer.Ordinal);

        public List<(HttpMethod Method, string Path, string? Authorization, string Body)> Seen { get; } = [];

        public TimeSpan Delay { get; init; }

        public bool Unreachable { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            lock (_gate)
            {
                Seen.Add((request.Method, request.RequestUri!.AbsolutePath, request.Headers.Authorization?.ToString(), body));
            }

            if (Unreachable)
            {
                throw new HttpRequestException("No connection could be made to 192.0.2.10.");
            }

            if (Delay > TimeSpan.Zero)
            {
                await Task.Delay(Delay, cancellationToken);
            }

            return Replies.TryGetValue(request.RequestUri!.AbsolutePath, out Func<HttpResponseMessage>? reply)
                ? reply()
                : TestDoubles.JsonReply("{}", HttpStatusCode.NotFound);
        }
    }

    // The program seam: every run recorded, with the result the test gives.
    private sealed class FakePrograms
    {
        public List<(string Program, IReadOnlyList<string> Arguments)> Runs { get; } = [];

        public QuickProcess.Result? Result { get; init; } = new(0, "{\"stopped\":true}", string.Empty, TimedOut: false);

        public Task<QuickProcess.Result?> RunAsync(string program, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken)
        {
            Runs.Add((program, arguments));
            return Task.FromResult(Result);
        }
    }

    private static EngineControl Control(FakeEngine engine, FakePrograms? programs = null, string? magnitude = @"C:\Tools\Magnitude CLI\magnitude.exe",
        TimeSpan? callTimeout = null) =>
        new(new EngineControlSeams(
            () => new HttpClient(engine, disposeHandler: false),
            (programs ?? new FakePrograms()).RunAsync,
            () => magnitude,
            callTimeout ?? TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(5)));

    private static EngineTarget Ollama(params string[] models) => new(NodeApi.Ollama, HubOllama, true, "on this computer", models);

    private static EngineTarget Junie(Uri? root = null, bool thisComputer = true) =>
        new(NodeApi.Junie, root ?? HubJunie, thisComputer, thisComputer ? "on this computer" : "on machine \"gpu-box\"", []);

    private static EngineTarget Magnitude(bool thisComputer = true) =>
        new(NodeApi.Magnitude, new Uri("http://127.0.0.1:10100/"), thisComputer, thisComputer ? "on this computer" : "on machine \"gpu-box\"", []);

    [Fact]
    public async Task Ollama_unloads_only_the_loaded_models_it_was_given_by_asking_for_them_with_keep_alive_zero()
    {
        var engine = new FakeEngine();
        engine.Replies["/api/ps"] = () => TestDoubles.JsonReply(
            "{\"models\":[{\"name\":\"qwen3:14b\",\"model\":\"qwen3:14b\"},{\"name\":\"llama3.2:latest\",\"model\":\"llama3.2:latest\"}]}");
        engine.Replies["/api/generate"] = () => TestDoubles.JsonReply("{\"done\":true,\"done_reason\":\"unload\"}");

        EngineTurnOffItem item = await Control(engine).TurnOffAsync(Ollama("qwen3:14b", "gemma3"), CancellationToken.None);

        Assert.Equal(EngineTurnOffItem.TurnedOff, item.Outcome);
        Assert.Equal("Unloaded 1 model from Ollama on this computer: qwen3:14b.", item.Message);
        (HttpMethod method, string path, _, string body) = Assert.Single(engine.Seen, seen => seen.Path == "/api/generate");
        Assert.Equal(HttpMethod.Post, method);
        Assert.Equal("/api/generate", path);
        Assert.Contains("\"model\":\"qwen3:14b\"", body, StringComparison.Ordinal);
        Assert.Contains("\"keep_alive\":0", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ollama_with_none_of_the_models_loaded_is_not_asked_to_load_one()
    {
        var engine = new FakeEngine();
        engine.Replies["/api/ps"] = () => TestDoubles.JsonReply("{\"models\":[]}");

        EngineTurnOffItem item = await Control(engine).TurnOffAsync(Ollama("qwen3:14b"), CancellationToken.None);

        Assert.Equal(EngineTurnOffItem.Nothing, item.Outcome);
        Assert.DoesNotContain(engine.Seen, seen => seen.Path == "/api/generate");
    }

    [Fact]
    public async Task Ollama_that_refuses_one_unload_reports_what_it_did_and_what_it_could_not()
    {
        var engine = new FakeEngine();
        engine.Replies["/api/ps"] = () => TestDoubles.JsonReply("{\"models\":[{\"name\":\"a:1\"},{\"name\":\"b:1\"}]}");
        int calls = 0;
        engine.Replies["/api/generate"] = () => Interlocked.Increment(ref calls) == 1
            ? TestDoubles.JsonReply("{}")
            : TestDoubles.JsonReply("{\"error\":\"boom\"}", HttpStatusCode.InternalServerError);

        EngineTurnOffItem item = await Control(engine).TurnOffAsync(Ollama("a:1", "b:1"), CancellationToken.None);

        Assert.Equal(EngineTurnOffItem.Failed, item.Outcome);
        Assert.Equal("Unloaded 1 model from Ollama on this computer: a:1. Could not unload from Ollama on this computer: b:1 (it answered with HTTP 500).", item.Message);
    }

    [Fact]
    public async Task Ollama_that_cannot_be_reached_is_a_failure_in_words_without_its_address()
    {
        var engine = new FakeEngine { Unreachable = true };

        EngineTurnOffItem item = await Control(engine).TurnOffAsync(Ollama("qwen3:14b"), CancellationToken.None);

        Assert.Equal(EngineTurnOffItem.Failed, item.Outcome);
        Assert.Equal("Could not turn off Ollama on this computer: it could not be reached.", item.Message);
        Assert.DoesNotContain("192.0.2.10", item.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_engine_that_does_not_answer_in_time_is_a_failure_and_not_a_wait()
    {
        var engine = new FakeEngine { Delay = TimeSpan.FromSeconds(30) };

        EngineTurnOffItem item = await Control(engine, callTimeout: TimeSpan.FromMilliseconds(100)).TurnOffAsync(Junie(), CancellationToken.None);

        Assert.Equal(EngineTurnOffItem.Failed, item.Outcome);
        Assert.Equal("Could not turn off Junie Local on this computer: it did not answer within 0.1 seconds.", item.Message);
    }

    [Fact]
    public async Task Junie_Local_is_asked_through_its_unload_request_with_its_key()
    {
        _environment.UseKey("test-key-1");
        var engine = new FakeEngine();
        engine.Replies["/v1/unload"] = () => TestDoubles.JsonReply("{\"status\":\"success\"}");

        EngineTurnOffItem item = await Control(engine).TurnOffAsync(Junie(RemoteJunie, thisComputer: false), CancellationToken.None);

        Assert.Equal(EngineTurnOffItem.TurnedOff, item.Outcome);
        Assert.Equal("Turned off Junie Local on machine \"gpu-box\": its model is unloaded, and it loads it again on its next request.", item.Message);
        (HttpMethod method, string path, string? authorization, _) = Assert.Single(engine.Seen);
        Assert.Equal(HttpMethod.Post, method);
        Assert.Equal("/v1/unload", path);
        Assert.Equal("Bearer test-key-1", authorization);
        Assert.DoesNotContain("test-key-1", item.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Junie_Local_with_no_model_loaded_says_so()
    {
        var engine = new FakeEngine();
        engine.Replies["/v1/unload"] = () => TestDoubles.JsonReply("{\"status\":\"no_model_loaded\"}");

        EngineTurnOffItem item = await Control(engine).TurnOffAsync(Junie(), CancellationToken.None);

        Assert.Equal(EngineTurnOffItem.Nothing, item.Outcome);
        Assert.Equal("Junie Local on this computer had no model loaded.", item.Message);
    }

    [Fact]
    public async Task Junie_Local_that_is_answering_a_request_is_left_on()
    {
        var engine = new FakeEngine();
        engine.Replies["/v1/unload"] = () => TestDoubles.JsonReply("{\"detail\":\"Inference requests are still in progress\"}", HttpStatusCode.Conflict);

        EngineTurnOffItem item = await Control(engine).TurnOffAsync(Junie(), CancellationToken.None);

        Assert.Equal(EngineTurnOffItem.Skipped, item.Outcome);
        Assert.Equal("Did not turn off Junie Local on this computer: it is answering a request right now.", item.Message);
    }

    [Fact]
    public async Task Junie_Local_that_refuses_the_key_says_how_to_give_it_one()
    {
        var engine = new FakeEngine();
        engine.Replies["/v1/unload"] = () => TestDoubles.JsonReply("{\"detail\":\"Invalid API key\"}", HttpStatusCode.Unauthorized);

        EngineTurnOffItem item = await Control(engine).TurnOffAsync(Junie(RemoteJunie, thisComputer: false), CancellationToken.None);

        Assert.Equal(EngineTurnOffItem.Failed, item.Outcome);
        Assert.StartsWith("Could not turn off Junie Local on machine \"gpu-box\": it refused the key (HTTP 401).", item.Message, StringComparison.Ordinal);
        Assert.Contains(NodeApi.JunieKeyVariable, item.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Magnitude_on_this_computer_is_stopped_with_its_own_program_and_fixed_arguments()
    {
        var programs = new FakePrograms();

        EngineTurnOffItem item = await Control(new FakeEngine(), programs).TurnOffAsync(Magnitude(), CancellationToken.None);

        Assert.Equal(EngineTurnOffItem.TurnedOff, item.Outcome);
        Assert.Equal("Turned off Magnitude on this computer: its model is stopped, and it loads it again on its next request.", item.Message);
        (string program, IReadOnlyList<string> arguments) = Assert.Single(programs.Runs);
        Assert.Equal(@"C:\Tools\Magnitude CLI\magnitude.exe", program);
        Assert.Equal(["models", "stop", "--json"], arguments);
    }

    [Fact]
    public async Task Magnitude_on_another_computer_gets_no_program_run_and_is_left_as_it_is()
    {
        var programs = new FakePrograms();
        var engine = new FakeEngine();

        EngineTurnOffItem item = await Control(engine, programs).TurnOffAsync(Magnitude(thisComputer: false), CancellationToken.None);

        Assert.Equal(EngineTurnOffItem.Skipped, item.Outcome);
        Assert.StartsWith("Did not turn off Magnitude on machine \"gpu-box\": the fleet can stop its model only on this computer.", item.Message, StringComparison.Ordinal);
        Assert.Empty(programs.Runs);
        Assert.Empty(engine.Seen);
    }

    [Fact]
    public async Task Magnitude_whose_program_is_not_installed_is_a_failure()
    {
        var programs = new FakePrograms();

        EngineTurnOffItem item = await Control(new FakeEngine(), programs, magnitude: null).TurnOffAsync(Magnitude(), CancellationToken.None);

        Assert.Equal(EngineTurnOffItem.Failed, item.Outcome);
        Assert.Empty(programs.Runs);
    }

    [Fact]
    public async Task Magnitude_with_no_model_running_is_told_apart_from_a_failure_by_its_error_code()
    {
        var idle = new FakePrograms { Result = new(1, string.Empty, "{\"error\":{\"message\":\"No model is active.\",\"code\":\"no_active_model\"}}", TimedOut: false) };
        var broken = new FakePrograms { Result = new(1, string.Empty, "{\"error\":{\"message\":\"Service at C:\\\\x is down\",\"code\":\"service_unavailable\"}}", TimedOut: false) };

        EngineTurnOffItem nothing = await Control(new FakeEngine(), idle).TurnOffAsync(Magnitude(), CancellationToken.None);
        EngineTurnOffItem failed = await Control(new FakeEngine(), broken).TurnOffAsync(Magnitude(), CancellationToken.None);

        Assert.Equal(EngineTurnOffItem.Nothing, nothing.Outcome);
        Assert.Equal(EngineTurnOffItem.Failed, failed.Outcome);
        Assert.Equal("Could not turn off Magnitude on this computer: it answered service_unavailable.", failed.Message);
    }

    [Fact]
    public async Task Magnitude_whose_program_hangs_is_a_failure_that_says_so()
    {
        var programs = new FakePrograms { Result = new(-1, string.Empty, string.Empty, TimedOut: true) };

        EngineTurnOffItem item = await Control(new FakeEngine(), programs).TurnOffAsync(Magnitude(), CancellationToken.None);

        Assert.Equal(EngineTurnOffItem.Failed, item.Outcome);
        Assert.Equal("Could not turn off Magnitude on this computer: its command-line program did not finish within 5 seconds.", item.Message);
    }

    [Fact]
    public async Task An_OpenAI_compatible_server_is_left_as_it_is_without_being_called()
    {
        var engine = new FakeEngine();
        var target = new EngineTarget(NodeApi.OpenAi, new Uri("http://127.0.0.1:1234/"), true, "on this computer", []);

        EngineTurnOffItem item = await Control(engine).TurnOffAsync(target, CancellationToken.None);

        Assert.Equal(EngineTurnOffItem.Skipped, item.Outcome);
        Assert.Equal("Did not turn off the OpenAI-compatible server on this computer: the fleet has no way to turn it off.", item.Message);
        Assert.Empty(engine.Seen);
    }

    [Theory]
    [InlineData("{\"error\":{\"message\":\"m\",\"code\":\"no_active_model\"}}", "no_active_model")]
    [InlineData("warning first\n{\"error\":{\"code\":\"service_unavailable\"}}", "service_unavailable")]
    [InlineData("{\"error\":{\"code\":\"Has Spaces\"}}", null)]
    [InlineData("not json", null)]
    [InlineData("", null)]
    public void Only_a_plain_snake_case_error_code_is_taken_from_Magnitudes_output(string text, string? expected) =>
        Assert.Equal(expected, EngineControl.MagnitudeErrorCode(text));
}
