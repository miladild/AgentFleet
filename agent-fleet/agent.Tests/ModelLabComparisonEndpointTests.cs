using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace AgentFleet.Tests;

public sealed class ModelLabComparisonEndpointTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "model-lab-compare-http-" + Guid.NewGuid().ToString("N"));
    private readonly string _source;

    public ModelLabComparisonEndpointTests()
    {
        _source = Path.Combine(_folder, "source");
        Directory.CreateDirectory(Path.Combine(_source, "scripts"));
        File.WriteAllText(Path.Combine(_source, "scripts", "Test-CandidateModel.ps1"), "# stub\n");
        Directory.CreateDirectory(Path.Combine(_source, "bench", "tasks", "lru-cache"));
        File.WriteAllText(Path.Combine(_source, "bench", "tasks", "lru-cache", "task.json"), "{}");
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private async Task<IHost> StartAsync(bool planBusy = false)
    {
        var ollama = new ModelLabFakeOllama();
        ollama.Replies["GET /api/tags"] = (HttpStatusCode.OK, """{"models":[{"name":"qwen2.5:7b"},{"name":"lab-tuned:latest"}]}""");
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["FLEET_CONFIG_PATH"] = Path.Combine(_folder, "fleet.config.json") })
            .Build();
        var configStore = new FleetConfigStore(configuration);
        FleetOptions options = FleetOptions.Load(configuration, configStore);
        options.ReplaceNodes(configStore.Current with { Nodes = [new("alpha", "http://alpha.example.test:11434/v1", "qwen2.5:7b", "test")] });
        string lab = Path.Combine(_folder, "lab");
        var lab_service = new ModelLabService(options, new ModelLabStore(Path.Combine(lab, "variants.json")), TestHttpClientFactory.Shared(ollama));
        var source = new ModelLabSource(Path.Combine(lab, "settings.json"));
        var comparisons = new ModelLabComparisonService(
            lab_service, source, new LabJobGate(), new FakeLabLauncher(), new BenchResultStore(lab),
            new ModelLabComparisonStore(Path.Combine(lab, "comparisons.json")), Path.Combine(lab, "runs"), new ModelLabPlanBusy(() => planBusy, TimeProvider.System), shell: "pwsh");

        return await new HostBuilder()
            .ConfigureWebHost(web => web
                .UseTestServer()
                .ConfigureServices(services => services.AddRouting())
                .Configure(app =>
                {
                    RequestGuard.Use(app, []);
                    app.UseRouting();
                    app.UseEndpoints(endpoints => ModelLabComparisonEndpoints.Map(endpoints, comparisons, source));
                }))
            .StartAsync();
    }

    private static StringContent Json(string body) => new(body, Encoding.UTF8, "application/json");

    [Fact]
    public async Task The_source_folder_is_read_checked_and_saved()
    {
        using IHost host = await StartAsync();
        HttpClient client = host.GetTestClient();

        using JsonDocument empty = JsonDocument.Parse(await client.GetStringAsync("/api/model-lab/settings"));
        Assert.Equal(JsonValueKind.Null, empty.RootElement.GetProperty("sourceDir").ValueKind);

        HttpResponseMessage missing = await client.PutAsync("/api/model-lab/settings", Json("""{"sourceDir":"C:/no/such/folder"}"""));
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Contains("does not exist", await missing.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        string body = JsonSerializer.Serialize(new { sourceDir = _source });
        HttpResponseMessage saved = await client.PutAsync("/api/model-lab/settings", Json(body));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        using JsonDocument tasks = JsonDocument.Parse(await client.GetStringAsync("/api/model-lab/tasks"));
        Assert.Equal("lru-cache", tasks.RootElement.GetProperty("tasks")[0].GetString());
    }

    [Fact]
    public async Task A_comparison_with_no_source_folder_is_refused_and_an_unknown_id_is_not_found()
    {
        using IHost host = await StartAsync();
        HttpClient client = host.GetTestClient();

        HttpResponseMessage refused = await client.PostAsync("/api/model-lab/comparisons",
            Json("""{"node":"alpha","baseline":"qwen2.5:7b","candidate":"lab-tuned","tasks":["lru-cache"],"repeat":1}"""));
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

        HttpResponseMessage notFound = await client.GetAsync("/api/model-lab/comparisons/0123456789abcdef0123456789abcdef");
        Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);

        using JsonDocument list = JsonDocument.Parse(await client.GetStringAsync("/api/model-lab/comparisons"));
        Assert.Empty(list.RootElement.GetProperty("comparisons").EnumerateArray());
    }

    [Fact]
    public async Task The_status_answers_busy_and_reason_in_camel_case_and_is_idle_when_nothing_runs()
    {
        using IHost host = await StartAsync();
        HttpClient client = host.GetTestClient();

        using JsonDocument status = JsonDocument.Parse(await client.GetStringAsync("/api/model-lab/status"));

        Assert.False(status.RootElement.GetProperty("busy").GetBoolean());
        Assert.Equal(JsonValueKind.Null, status.RootElement.GetProperty("reason").ValueKind);
    }

    [Fact]
    public async Task A_comparison_is_accepted_with_202_and_a_running_plan_answers_409()
    {
        using IHost host = await StartAsync();
        HttpClient client = host.GetTestClient();
        await client.PutAsync("/api/model-lab/settings", Json(JsonSerializer.Serialize(new { sourceDir = _source })));
        string request = """{"node":"alpha","baseline":"qwen2.5:7b","candidate":"lab-tuned","tasks":["lru-cache"],"repeat":1}""";

        HttpResponseMessage accepted = await client.PostAsync("/api/model-lab/comparisons", Json(request));
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        using JsonDocument created = JsonDocument.Parse(await accepted.Content.ReadAsStringAsync());
        string id = created.RootElement.GetProperty("id").GetString()!;

        HttpResponseMessage second = await client.PostAsync("/api/model-lab/comparisons", Json(request));
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);

        HttpResponseMessage stop = await client.PostAsync($"/api/model-lab/comparisons/{id}/stop", null);
        Assert.Equal(HttpStatusCode.OK, stop.StatusCode);

        // The stopped job writes its outcome in the background; wait for that so the folder can be removed afterwards.
        string status = "running";
        for (int attempt = 0; attempt < 100 && status == "running"; attempt++)
        {
            using JsonDocument current = JsonDocument.Parse(await client.GetStringAsync($"/api/model-lab/comparisons/{id}"));
            status = current.RootElement.GetProperty("status").GetString()!;
            await Task.Delay(20);
        }

        Assert.Equal("cancelled", status);
    }

    [Fact]
    public async Task A_busy_plan_answers_409_to_a_comparison()
    {
        using IHost host = await StartAsync(planBusy: true);
        HttpClient client = host.GetTestClient();
        await client.PutAsync("/api/model-lab/settings", Json(JsonSerializer.Serialize(new { sourceDir = _source })));

        HttpResponseMessage response = await client.PostAsync("/api/model-lab/comparisons",
            Json("""{"node":"alpha","baseline":"qwen2.5:7b","candidate":"lab-tuned","tasks":["lru-cache"],"repeat":1}"""));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }
}
