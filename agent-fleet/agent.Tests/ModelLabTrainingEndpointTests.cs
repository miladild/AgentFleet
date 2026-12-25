using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace AgentFleet.Tests;

public sealed class ModelLabTrainingEndpointTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "model-lab-train-http-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private async Task<(IHost Host, FakeLabWsl Wsl)> StartAsync(IModelLabDatasets? datasets = null)
    {
        var wsl = new FakeLabWsl { PythonReady = false };
        var source = new ModelLabSource(Path.Combine(_folder, "settings.json"));
        string sourceDir = Path.Combine(_folder, "source");
        Directory.CreateDirectory(Path.Combine(sourceDir, "scripts", "model-lab"));
        File.WriteAllText(Path.Combine(sourceDir, "scripts", "Test-CandidateModel.ps1"), "# stub\n");
        source.Save(sourceDir);
        var training = new ModelLabTrainingService(
            source, new LabJobGate(), new FakeLabLauncher(), wsl, wsl, new FakeModelLabRegistrar(),
            datasets ?? new NoModelLabDatasets(), new ModelLabOllama(TestHttpClientFactory.Shared(new ModelLabFakeOllama())),
            new Uri("http://127.0.0.1:11434/"), new FakeCardComputer().Guard(), new ModelLabTrainingStore(Path.Combine(_folder, "training.json")),
            () => false, ModelLabTrainingPaths.DefaultDistro);

        IHost host = await new HostBuilder()
            .ConfigureWebHost(web => web
                .UseTestServer()
                .ConfigureServices(services => services.AddRouting())
                .Configure(app =>
                {
                    RequestGuard.Use(app, []);
                    app.UseRouting();
                    app.UseEndpoints(endpoints => ModelLabTrainingEndpoints.Map(endpoints, training));
                }))
            .StartAsync();
        return (host, wsl);
    }

    private sealed class FixedDatasets(string path) : IModelLabDatasets
    {
        public string? PathFor(string datasetId) => path;
    }

    private static StringContent Json(string body) => new(body, Encoding.UTF8, "application/json");

    [Fact]
    public async Task The_bases_answer_with_four_bases_and_an_environment_problem_when_python_is_missing()
    {
        (IHost host, _) = await StartAsync();
        using (host)
        {
            HttpClient client = host.GetTestClient();

            using JsonDocument document = JsonDocument.Parse(await client.GetStringAsync("/api/model-lab/training/bases"));
            JsonElement root = document.RootElement;

            Assert.Equal(4, root.GetProperty("bases").GetArrayLength());
            Assert.Equal("qwen3.5:4b", root.GetProperty("bases")[0].GetProperty("stockModel").GetString());
            Assert.False(root.GetProperty("environment").GetProperty("ready").GetBoolean());
            Assert.Equal(JsonValueKind.String, root.GetProperty("environment").GetProperty("problem").ValueKind);
        }
    }

    [Fact]
    public async Task The_bases_keep_the_environment_check_until_refresh_asks_wsl_again()
    {
        (IHost host, FakeLabWsl wsl) = await StartAsync();
        using (host)
        {
            HttpClient client = host.GetTestClient();
            using JsonDocument first = JsonDocument.Parse(await client.GetStringAsync("/api/model-lab/training/bases"));
            Assert.False(first.RootElement.GetProperty("environment").GetProperty("ready").GetBoolean());

            wsl.PythonReady = true;
            using JsonDocument kept = JsonDocument.Parse(await client.GetStringAsync("/api/model-lab/training/bases"));
            Assert.False(kept.RootElement.GetProperty("environment").GetProperty("ready").GetBoolean());

            using JsonDocument refreshed = JsonDocument.Parse(await client.GetStringAsync("/api/model-lab/training/bases?refresh=true"));
            Assert.True(refreshed.RootElement.GetProperty("environment").GetProperty("ready").GetBoolean());
        }
    }

    [Fact]
    public async Task The_ready_route_answers_every_check_in_order_with_a_fix_for_each_that_fails()
    {
        string dataset = Path.Combine(_folder, "data.jsonl");
        (IHost host, _) = await StartAsync(new FixedDatasets(dataset));
        File.WriteAllText(dataset, "{}\n");
        using (host)
        {
            HttpResponseMessage response = await host.GetTestClient().PostAsync("/api/model-lab/training/ready",
                Json("""{"baseModel":"unsloth/Qwen3-0.6B","stockModel":"qwen3:0.6b","datasetId":"ds1","name":"x","epochs":1,"maxSteps":0,"learningRate":0.0002,"maxSeqLength":2048,"includeBaseline":true}"""));

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.False(document.RootElement.GetProperty("ready").GetBoolean());
            JsonElement[] checks = [.. document.RootElement.GetProperty("checks").EnumerateArray()];
            Assert.Equal(["engine", "name", "ollama", "card", "disk", "plan", "lab"], checks.Select(check => check.GetProperty("id").GetString()));
            Assert.All(checks, check => Assert.Equal(["id", "ok", "text", "fix"], check.EnumerateObject().Select(property => property.Name)));
            Assert.All(checks, check => Assert.Equal(check.GetProperty("ok").GetBoolean(), check.GetProperty("fix").ValueKind == JsonValueKind.Null));
        }
    }

    [Fact]
    public async Task Bad_requests_answer_400_and_unknown_jobs_answer_404_with_an_error_body()
    {
        (IHost host, _) = await StartAsync();
        using (host)
        {
            HttpClient client = host.GetTestClient();

            HttpResponseMessage bad = await client.PostAsync("/api/model-lab/training",
                Json("""{"baseModel":"unsloth/Qwen3-0.6B","stockModel":null,"datasetId":"ds1","name":"x","epochs":1,"maxSteps":0,"learningRate":0.0002,"maxSeqLength":2048}"""));
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
            using JsonDocument error = JsonDocument.Parse(await bad.Content.ReadAsStringAsync());
            Assert.Equal(JsonValueKind.String, error.RootElement.GetProperty("error").ValueKind);

            HttpResponseMessage missing = await client.GetAsync("/api/model-lab/training/0123456789abcdef0123456789abcdef");
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
            HttpResponseMessage nothingToAdd = await client.PostAsync("/api/model-lab/training/0123456789abcdef0123456789abcdef/register", null);
            Assert.Equal(HttpStatusCode.NotFound, nothingToAdd.StatusCode);
            Assert.Contains("No training job", await nothingToAdd.Content.ReadAsStringAsync(), StringComparison.Ordinal);

            using JsonDocument list = JsonDocument.Parse(await client.GetStringAsync("/api/model-lab/training"));
            Assert.Empty(list.RootElement.GetProperty("jobs").EnumerateArray());
        }
    }
}
