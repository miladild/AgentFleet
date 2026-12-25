using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace AgentFleet.Tests;

/// <summary>
/// The routes that start a machine's engine from the machines list. A request names a configured machine and nothing else: its
/// body and query are not read, so nothing in it can choose what runs; the answers hold the version at most and never a path or
/// a key; and every start is logged as one sentence. Everything runs against a scratch install folder with a fake program and
/// gateway: no real process is started.
/// </summary>
[Collection(JunieEnvironment.Collection)]
public sealed class MachineEngineEndpointTests : IDisposable
{
    private const string Key = "test-key-1";
    private const string ModelList = "{\"object\":\"list\",\"data\":[{\"id\":\"local-model-a\",\"object\":\"model\"}]}";

    private readonly ScratchFolder _install = new("fleet-engine-install-", ScratchTeardown.Tolerant);
    private readonly ScratchFolder _config = new("fleet-engine-config-", ScratchTeardown.Tolerant);
    private readonly JunieEnvironment _environment = new();

    public void Dispose()
    {
        _environment.Dispose();
        _config.Dispose();
        _install.Dispose();
    }

    // Junie Local's gateway: nothing listens until the fake program has run, then it lists its model. Every request is recorded.
    private sealed class Gateway : HttpMessageHandler
    {
        public bool Up { get; set; }

        public List<Uri> Seen { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (Seen)
            {
                Seen.Add(request.RequestUri!);
            }

            return Up
                ? Task.FromResult(TestDoubles.JsonReply(ModelList))
                : throw new HttpRequestException("No connection could be made to 192.0.2.10.");
        }
    }

    // The start program: records each run, and brings the gateway up the way the real one does when it ends well.
    private sealed class StartProgram(Gateway gateway)
    {
        public List<(string Program, IReadOnlyList<string> Arguments, string Folder)> Runs { get; } = [];

        public QuickProcess.Result? Result { get; set; } = new(0, string.Empty, string.Empty, TimedOut: false);

        /// <summary>The program is running.</summary>
        public TaskCompletionSource Running { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Keeps the program running until the test ends it. Not set: it ends at once.</summary>
        public TaskCompletionSource? Hold { get; set; }

        public async Task<QuickProcess.Result?> RunAsync(string program, IReadOnlyList<string> arguments, string folder, TimeSpan timeout, CancellationToken cancellationToken)
        {
            Runs.Add((program, arguments, folder));
            Running.TrySetResult();
            if (Hold is not null)
            {
                await Hold.Task.WaitAsync(cancellationToken);
            }

            gateway.Up = Result is { ExitCode: 0, TimedOut: false };
            return Result;
        }
    }

    private sealed record Rig(IHost Host, Gateway Gateway, StartProgram Program, FleetHealthMonitor Health, RecordingLogger Logger) : IDisposable
    {
        public HttpClient Client => Host.GetTestClient();

        public void Dispose() => Host.Dispose();
    }

    private IConfiguration ConfigurationFile() =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["FLEET_CONFIG_PATH"] = _config.Combine("fleet.config.json") })
            .Build();

    // The machines of the test: the hub (Ollama, another computer), Junie Local on this computer at its usual port, Junie Local on
    // another computer, and a second engine on this computer's usual port that is not Junie Local.
    private FleetOptions Options()
    {
        var store = new FleetConfigStore(ConfigurationFile());
        store.Save(store.Current with
        {
            Nodes =
            [
                new("hub", "http://hub.example.test/v1", "m", "hub", "heavy", Fallback: true),
                new("fast", "http://127.0.0.1:19239", "local-model-a", "worker", "standard", Api: "junie"),
                new("remote", "http://worker-a.example.test:19239", "local-model-a", "worker", "standard", Api: "junie"),
                new("plain", "http://127.0.0.1:11434", "m:7b", "worker", "standard"),
            ]
        });
        return FleetOptions.Load(ConfigurationFile(), store);
    }

    // A complete install of 0.4.6 with Junie Local's own settings, and a gateway that is down.
    private async Task<Rig> StartAsync(bool installed = true)
    {
        if (installed)
        {
            string settings = _install.WriteFile("server-config.json", "{\"api_key\":\"" + Key + "\",\"port\":19239}");
            _environment.UseSettingsFile(settings);
            Directory.CreateDirectory(_install.Combine("versions", "0.4.6"));
            File.WriteAllText(_install.Combine("versions", "0.4.6", JunieLauncher.ProgramName), "not a real program");
            File.WriteAllText(_install.Combine("versions", ".0.4.6.installed"), string.Empty);
            _install.WriteFile("current", "0.4.6\n");
        }

        var gateway = new Gateway();
        var program = new StartProgram(gateway);
        var control = new EngineControl(new EngineControlSeams(
            () => new HttpClient(gateway, disposeHandler: false),
            (_, _, _, _) => Task.FromResult<QuickProcess.Result?>(null),
            () => null,
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(5),
            program.RunAsync,
            (_, _) => Task.CompletedTask,
            new ManualClock()));
        FleetOptions options = Options();
        var health = new FleetHealthMonitor(options, TestHttpClientFactory.Shared(gateway));
        var logger = new RecordingLogger();
        var services = new MachineEngineServices(control, options, health, logger);
        IHost host = await new HostBuilder()
            .ConfigureWebHost(web => web
                .UseTestServer()
                .ConfigureServices(registered => registered.AddRouting())
                .Configure(app =>
                {
                    RequestGuard.Use(app, []);
                    app.UseRouting();
                    app.UseEndpoints(endpoints => MachineEngineEndpoints.Map(endpoints, services));
                }))
            .StartAsync();
        return new Rig(host, gateway, program, health, logger);
    }

    // Why the health check last found the machine down: nothing listens at its address.
    private static NodeDiagnosis Down() =>
        new(NodeCause.PortClosed, "Nothing is listening at the machine's address.", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "Asked again.");

    private static async Task<JsonElement> JsonOf(HttpResponseMessage response)
    {
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.Clone();
    }

    // ---- what can be started ----

    [Fact]
    public async Task A_machine_the_fleet_can_start_says_so_and_names_the_version_and_no_path()
    {
        using Rig rig = await StartAsync();

        using HttpResponseMessage response = await rig.Client.GetAsync("/api/machines/fast/engine");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        string text = await response.Content.ReadAsStringAsync();
        JsonElement body = JsonDocument.Parse(text).RootElement;
        Assert.True(body.GetProperty("canStart").GetBoolean());
        Assert.Equal("0.4.6", body.GetProperty("version").GetString());
        Assert.DoesNotContain(_install.Path, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("junie-local", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Key, text, StringComparison.Ordinal);
        Assert.Empty(rig.Program.Runs);
    }

    [Fact]
    public async Task A_machine_whose_gateway_already_answers_has_nothing_to_start()
    {
        using Rig rig = await StartAsync();
        rig.Gateway.Up = true;

        JsonElement body = await JsonOf(await rig.Client.GetAsync("/api/machines/fast/engine"));

        Assert.False(body.GetProperty("canStart").GetBoolean());
        Assert.Equal("0.4.6", body.GetProperty("version").GetString());
    }

    [Theory]
    [InlineData("hub")]
    [InlineData("remote")]
    [InlineData("plain")]
    public async Task A_machine_the_fleet_cannot_start_says_so_and_names_no_version(string name)
    {
        using Rig rig = await StartAsync();

        JsonElement body = await JsonOf(await rig.Client.GetAsync($"/api/machines/{name}/engine"));

        Assert.False(body.GetProperty("canStart").GetBoolean());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("version").ValueKind);
    }

    [Fact]
    public async Task Without_an_install_nothing_can_be_started()
    {
        using Rig rig = await StartAsync(installed: false);

        JsonElement body = await JsonOf(await rig.Client.GetAsync("/api/machines/fast/engine"));

        Assert.False(body.GetProperty("canStart").GetBoolean());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("version").ValueKind);
    }

    // ---- a name that is not a configured machine ----

    [Theory]
    [InlineData("nobody")]
    [InlineData("FAST")]
    [InlineData("fast%20")]
    [InlineData("..%2F..%2Fwindows")]
    [InlineData("http%3A%2F%2F203.0.113.9%3A19239")]
    [InlineData("127.0.0.1")]
    [InlineData("junie-local")]
    public async Task A_name_that_is_not_a_configured_machine_is_not_found_and_nothing_runs_or_is_asked(string name)
    {
        using Rig rig = await StartAsync();

        using HttpResponseMessage get = await rig.Client.GetAsync($"/api/machines/{name}/engine");
        using HttpResponseMessage post = await rig.Client.PostAsync($"/api/machines/{name}/engine", content: null);

        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, post.StatusCode);
        Assert.Empty(rig.Program.Runs);
        Assert.Empty(rig.Gateway.Seen);
    }

    // ---- starting ----

    [Fact]
    public async Task A_start_runs_only_control_start_whatever_the_request_carries()
    {
        using Rig rig = await StartAsync();
        const string body = "{\"program\":\"cmd.exe\",\"arguments\":[\"/c\",\"calc\"],\"folder\":\"C:\\\\Windows\",\"url\":\"http://203.0.113.9:19239/v1\",\"port\":1}";
        using var content = new StringContent(body, Encoding.UTF8, "application/json");

        using HttpResponseMessage response = await rig.Client.PostAsync(
            "/api/machines/fast/engine?program=cmd.exe&arguments=/c&folder=C:/Windows&url=http://203.0.113.9:19239/v1&port=1&name=remote", content);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        (string program, IReadOnlyList<string> arguments, string folder) = Assert.Single(rig.Program.Runs);
        Assert.Equal(_install.Combine("versions", "0.4.6", JunieLauncher.ProgramName), program);
        Assert.Equal(["control", "start"], arguments);
        Assert.Equal(_install.Combine("versions", "0.4.6"), folder);
        // Only this computer's gateway was asked about, and the request's address was never used.
        Assert.All(rig.Gateway.Seen, seen => Assert.Equal("127.0.0.1", seen.Host));
    }

    [Fact]
    public async Task A_start_that_works_answers_started_and_makes_the_health_checks_look_again()
    {
        using Rig rig = await StartAsync();
        rig.Health.SetDiagnosis("fast", Down());
        Assert.True(rig.Health.TryGetDiagnosis("fast", out _));

        using HttpResponseMessage response = await rig.Client.PostAsync("/api/machines/fast/engine", content: null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        JsonElement body = await JsonOf(response);
        Assert.True(body.GetProperty("started").GetBoolean());
        Assert.Equal("Started Junie Local for machine \"fast\": it answers and lists its model.", body.GetProperty("message").GetString());
        Assert.False(rig.Health.TryGetDiagnosis("fast", out _));
    }

    [Fact]
    public async Task A_start_the_fleet_may_not_make_is_a_conflict_that_runs_nothing()
    {
        using Rig rig = await StartAsync();

        using HttpResponseMessage remote = await rig.Client.PostAsync("/api/machines/remote/engine", content: null);
        using HttpResponseMessage plain = await rig.Client.PostAsync("/api/machines/plain/engine", content: null);
        using HttpResponseMessage hub = await rig.Client.PostAsync("/api/machines/hub/engine", content: null);

        Assert.All(new[] { remote, plain, hub }, response => Assert.Equal(HttpStatusCode.Conflict, response.StatusCode));
        Assert.Equal(
            "Did not start Junie Local for machine \"remote\": the fleet starts it only for an address on this computer (127.0.0.1 or localhost).",
            (await JsonOf(remote)).GetProperty("error").GetString());
        Assert.Equal(
            "Did not start Ollama for machine \"plain\": the fleet has no way to start it.",
            (await JsonOf(plain)).GetProperty("error").GetString());
        Assert.Empty(rig.Program.Runs);
        Assert.Empty(rig.Gateway.Seen);
    }

    [Fact]
    public async Task A_gateway_that_already_answers_is_a_conflict_and_is_not_started_again()
    {
        using Rig rig = await StartAsync();
        rig.Gateway.Up = true;

        using HttpResponseMessage response = await rig.Client.PostAsync("/api/machines/fast/engine", content: null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("Did not start Junie Local for machine \"fast\": it already answers.", (await JsonOf(response)).GetProperty("error").GetString());
        Assert.Empty(rig.Program.Runs);
    }

    [Fact]
    public async Task A_start_that_was_run_and_failed_is_a_bad_gateway_with_the_exit_code()
    {
        using Rig rig = await StartAsync();
        rig.Program.Result = new QuickProcess.Result(3, "some output", "some error", TimedOut: false);

        using HttpResponseMessage response = await rig.Client.PostAsync("/api/machines/fast/engine", content: null);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        string error = (await JsonOf(response)).GetProperty("error").GetString()!;
        Assert.Equal("Could not start Junie Local for machine \"fast\": its start command ended with exit code 3.", error);
        Assert.DoesNotContain("some output", error, StringComparison.Ordinal);
        Assert.DoesNotContain("some error", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_second_start_right_after_the_first_runs_nothing_more()
    {
        using Rig rig = await StartAsync();
        rig.Program.Result = new QuickProcess.Result(3, string.Empty, string.Empty, TimedOut: false);

        using HttpResponseMessage first = await rig.Client.PostAsync("/api/machines/fast/engine", content: null);
        using HttpResponseMessage second = await rig.Client.PostAsync("/api/machines/fast/engine", content: null);

        Assert.Equal(HttpStatusCode.BadGateway, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Single(rig.Program.Runs);
    }

    [Fact]
    public async Task An_unfinished_start_does_not_make_the_health_checks_forget_what_they_know()
    {
        using Rig rig = await StartAsync();
        rig.Program.Result = new QuickProcess.Result(3, string.Empty, string.Empty, TimedOut: false);
        rig.Health.SetDiagnosis("fast", Down());

        using HttpResponseMessage response = await rig.Client.PostAsync("/api/machines/fast/engine", content: null);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.True(rig.Health.TryGetDiagnosis("fast", out _));
    }

    [Fact]
    public async Task A_start_goes_on_when_its_page_is_closed_and_its_outcome_is_logged_and_makes_the_health_checks_look_again()
    {
        using Rig rig = await StartAsync();
        rig.Program.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Health.SetDiagnosis("fast", Down());
        using var page = new CancellationTokenSource();

        Task<HttpResponseMessage> request = rig.Client.PostAsync("/api/machines/fast/engine", content: null, page.Token);
        await rig.Program.Running.Task;
        await page.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
        rig.Program.Hold.SetResult();

        await Poll.UntilAsync(() => Task.FromResult(!rig.Health.TryGetDiagnosis("fast", out _)));
        Assert.Contains("Started Junie Local for machine \"fast\"", Assert.Single(rig.Logger.Messages), StringComparison.Ordinal);
    }

    // ---- what is answered and logged ----

    [Fact]
    public async Task Every_start_is_logged_as_one_sentence_and_no_answer_or_log_holds_the_key_or_a_path()
    {
        using Rig rig = await StartAsync();
        var answers = new List<string>();
        foreach (string name in new[] { "remote", "fast", "fast" })
        {
            using HttpResponseMessage response = await rig.Client.PostAsync($"/api/machines/{name}/engine", content: null);
            answers.Add(await response.Content.ReadAsStringAsync());
        }

        answers.Add(await rig.Client.GetStringAsync("/api/machines/fast/engine"));

        // The first is refused (another computer), the second starts, the third finds it answering.
        Assert.Equal(3, rig.Logger.Entries.Count);
        Assert.All(rig.Logger.Entries, entry => Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Information, entry.Level));
        string[] everything = [.. answers, .. rig.Logger.Messages];
        foreach (string text in everything)
        {
            Assert.DoesNotContain(Key, text, StringComparison.Ordinal);
            Assert.DoesNotContain(_install.Path, text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(JunieLauncher.ProgramName, text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("192.0.2.10", text, StringComparison.Ordinal);
            Assert.DoesNotContain("worker-a.example.test", text, StringComparison.Ordinal);
        }
    }
}
