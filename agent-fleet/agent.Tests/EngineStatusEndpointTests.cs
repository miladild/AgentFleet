using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;

namespace AgentFleet.Tests;

/// <summary>
/// What the health and fleet status routes say about a Junie Local machine's model: whether it is unloaded, loading, idle or busy, how
/// many requests run and wait, the graphics memory and the context limit. The fleet keeps what the engine's status last said, and the
/// routes only pass it on: numbers and the fixed phase word, never anything the engine wrote as text. A machine with no state
/// (another kind of engine, or a status that cannot be read) has a null engine. The engine is a stand-in; nothing real is asked.
/// </summary>
[Collection(JunieEnvironment.Collection)]
public sealed class EngineStatusEndpointTests : IDisposable
{
    private readonly ScratchFolder _directory = new("fleet-engine-status-", ScratchTeardown.Tolerant);
    private readonly JunieEnvironment _environment = new();
    private readonly ManualClock _clock = new();

    public void Dispose()
    {
        _environment.Dispose();
        _directory.Dispose();
    }

    // The hub (an Ollama, which has no engine state) and one Junie Local machine, whose status the stand-in answers as given (null: 404).
    // The machine's status is read once before the routes are asked, as the health check does.
    private async Task<WebApplication> StartAsync(string? status)
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["FLEET_CONFIG_PATH"] = Path.Combine(_directory, "fleet.config.json") })
            .Build();
        var store = new FleetConfigStore(configuration);
        store.Save(store.Current with
        {
            Nodes =
            [
                new("hub", "http://hub.example.test/v1", "m", "hub", "heavy", Fallback: true),
                new("fast", FakeJunieGateway.Address, FakeJunieGateway.Model, "worker", "standard", Api: "junie"),
            ]
        });
        FleetOptions options = FleetOptions.Load(configuration, store);
        var gateway = new FakeJunieGateway { Status = status };
        var health = new FleetHealthMonitor(options, TestHttpClientFactory.Shared(gateway), time: _clock);
        await health.GetNodeAsync("fast", forceProbe: true);

        var engines = new EngineControl(new EngineControlSeams(
            () => new HttpClient(gateway, disposeHandler: false),
            (_, _, _, _) => Task.FromResult<QuickProcess.Result?>(null),
            () => null,
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(5)));

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        WebApplication app = builder.Build();
        StatusEndpoints.Map(app, new StatusEndpointServices(health, options, new FleetModeService(store), new FleetPlanModeService(store), new FleetActivityLog(), engines));
        await app.StartAsync();
        return app;
    }

    // The machine's entry in the route's answer, and the answer's whole text.
    private static async Task<(JsonElement Node, string Text)> NodeAsync(WebApplication app, string route, string name)
    {
        using HttpResponseMessage response = await app.GetTestClient().GetAsync(route);
        string text = await response.Content.ReadAsStringAsync();
        using JsonDocument document = JsonDocument.Parse(text);
        JsonElement node = document.RootElement.GetProperty("nodes").EnumerateArray().Single(entry => entry.GetProperty("name").GetString() == name).Clone();
        return (node, text);
    }

    [Theory]
    [InlineData("/api/fleet-status")]
    [InlineData("/health")]
    public async Task The_fleet_status_carries_a_junie_machines_engine_state_and_no_text_from_the_engine(string route)
    {
        string status = FakeJunieGateway.StatusJson(loaded: true, windowsStatus: "ready", detail: "SECRET-DETAIL-TEXT", warmupError: "SECRET-WARMUP-ERROR");
        await using WebApplication app = await StartAsync(status);

        (JsonElement node, string text) = await NodeAsync(app, route, "fast");

        JsonElement engine = node.GetProperty("engine");
        Assert.Equal("idle", engine.GetProperty("activity").GetString());
        Assert.Equal(0, engine.GetProperty("running").GetInt32());
        Assert.Equal(0, engine.GetProperty("waiting").GetInt32());
        Assert.Equal(14249, engine.GetProperty("gpuFreeMiB").GetInt32());
        Assert.Equal(16376, engine.GetProperty("gpuTotalMiB").GetInt32());
        Assert.Equal(500000, engine.GetProperty("contextLimit").GetInt32());
        Assert.True(engine.TryGetProperty("readAtUtc", out _));
        Assert.DoesNotContain("SECRET", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/api/fleet-status")]
    [InlineData("/health")]
    public async Task A_machine_without_engine_state_has_a_null_engine(string route)
    {
        // The hub is an Ollama, which has none; the Junie Local machine's status answers 404, as a version that has no status does.
        await using WebApplication app = await StartAsync(status: null);

        Assert.Equal(JsonValueKind.Null, (await NodeAsync(app, route, "hub")).Node.GetProperty("engine").ValueKind);
        Assert.Equal(JsonValueKind.Null, (await NodeAsync(app, route, "fast")).Node.GetProperty("engine").ValueKind);
    }

    [Fact]
    public async Task A_busy_engine_says_how_many_requests_run_and_how_many_wait()
    {
        await using WebApplication app = await StartAsync(FakeJunieGateway.Busy(waiting: 2));

        JsonElement engine = (await NodeAsync(app, "/api/fleet-status", "fast")).Node.GetProperty("engine");

        Assert.Equal("busy", engine.GetProperty("activity").GetString());
        Assert.Equal(1, engine.GetProperty("running").GetInt32());
        Assert.Equal(2, engine.GetProperty("waiting").GetInt32());
    }

    [Fact]
    public async Task An_unloaded_model_has_no_graphics_memory_figures()
    {
        await using WebApplication app = await StartAsync(FakeJunieGateway.Unloaded);

        JsonElement engine = (await NodeAsync(app, "/api/fleet-status", "fast")).Node.GetProperty("engine");

        Assert.Equal("unloaded", engine.GetProperty("activity").GetString());
        Assert.Equal(JsonValueKind.Null, engine.GetProperty("gpuFreeMiB").ValueKind);
        Assert.Equal(JsonValueKind.Null, engine.GetProperty("gpuTotalMiB").ValueKind);
        Assert.Equal(500000, engine.GetProperty("contextLimit").GetInt32());
    }

    [Fact]
    public async Task A_model_that_is_loading_is_said_to_be_loading()
    {
        await using WebApplication app = await StartAsync(FakeJunieGateway.Loading);

        Assert.Equal("loading", (await NodeAsync(app, "/api/fleet-status", "fast")).Node.GetProperty("engine").GetProperty("activity").GetString());
    }

    [Fact]
    public async Task A_status_that_does_not_say_whether_the_model_is_loaded_gives_an_unknown_activity_and_no_numbers()
    {
        await using WebApplication app = await StartAsync("{}");

        JsonElement engine = (await NodeAsync(app, "/api/fleet-status", "fast")).Node.GetProperty("engine");

        Assert.Equal("unknown", engine.GetProperty("activity").GetString());
        Assert.Equal(JsonValueKind.Null, engine.GetProperty("running").ValueKind);
        Assert.Equal(JsonValueKind.Null, engine.GetProperty("contextLimit").ValueKind);
    }
}
