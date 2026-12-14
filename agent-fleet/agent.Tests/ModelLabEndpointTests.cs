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

public sealed class ModelLabEndpointTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "model-lab-endpoints-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    // The same guard that stands in front of the whole app is put in front of these routes.
    private async Task<IHost> StartAsync(ModelLabFakeOllama ollama)
    {
        Directory.CreateDirectory(_folder);
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["FLEET_CONFIG_PATH"] = Path.Combine(_folder, "fleet.config.json") })
            .Build();
        var configStore = new FleetConfigStore(configuration);
        FleetOptions options = FleetOptions.Load(configuration, configStore);
        options.ReplaceNodes(configStore.Current with { Nodes = [new("alpha", "http://alpha.example.test:11434/v1", "qwen2.5:7b", "test")] });
        var service = new ModelLabService(options, new ModelLabStore(Path.Combine(_folder, "variants.json")), TestHttpClientFactory.Shared(ollama));

        return await new HostBuilder()
            .ConfigureWebHost(web => web
                .UseTestServer()
                .ConfigureServices(services => services.AddRouting())
                .Configure(app =>
                {
                    RequestGuard.Use(app, []);
                    app.UseRouting();
                    app.UseEndpoints(endpoints => ModelLabEndpoints.Map(endpoints, service));
                }))
            .StartAsync();
    }

    private static ModelLabFakeOllama Healthy()
    {
        var ollama = new ModelLabFakeOllama();
        ollama.Replies["GET /api/tags"] = (HttpStatusCode.OK, """{"models":[{"name":"qwen2.5:7b"}]}""");
        ollama.Replies["POST /api/show"] = (HttpStatusCode.OK, """{"capabilities":["completion","tools"]}""");
        ollama.Replies["POST /api/create"] = (HttpStatusCode.OK, """{"status":"success"}""");
        return ollama;
    }

    private static StringContent Json(string body) => new(body, Encoding.UTF8, "application/json");

    [Fact]
    public async Task A_request_addressed_to_another_name_is_refused_before_any_route()
    {
        using IHost host = await StartAsync(Healthy());
        HttpClient client = host.GetTestClient();
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/model-lab/machines");
        request.Headers.Host = "evil.example.com";

        HttpResponseMessage response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Machines_lists_the_text_machines()
    {
        using IHost host = await StartAsync(Healthy());

        using JsonDocument body = JsonDocument.Parse(await host.GetTestClient().GetStringAsync("/api/model-lab/machines"));

        JsonElement machine = body.RootElement.GetProperty("machines")[0];
        Assert.Equal("alpha", machine.GetProperty("node").GetString());
        Assert.Equal("qwen2.5:7b", machine.GetProperty("model").GetString());
    }

    [Fact]
    public async Task Creating_a_variant_answers_201_with_the_camel_case_record()
    {
        using IHost host = await StartAsync(Healthy());

        HttpResponseMessage response = await host.GetTestClient().PostAsync(
            "/api/model-lab/variants",
            Json("""{"node":"alpha","baseModel":"qwen2.5:7b","name":"hot","parameters":{"temperature":0.2},"system":null}"""));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("lab-hot", body.RootElement.GetProperty("name").GetString());
        Assert.Equal("qwen2.5:7b", body.RootElement.GetProperty("baseModel").GetString());
        Assert.True(body.RootElement.GetProperty("toolsSupported").GetBoolean());
        Assert.Equal("settings", body.RootElement.GetProperty("kind").GetString());
    }

    [Fact]
    public async Task Errors_answer_with_their_status_and_an_error_body()
    {
        using IHost host = await StartAsync(Healthy());
        HttpClient client = host.GetTestClient();

        HttpResponseMessage unknownNode = await client.GetAsync("/api/model-lab/models?node=nobody");
        HttpResponseMessage badName = await client.PostAsync(
            "/api/model-lab/variants",
            Json("""{"node":"alpha","baseModel":"qwen2.5:7b","name":"Bad Name","parameters":{}}"""));
        HttpResponseMessage unknownId = await client.DeleteAsync("/api/model-lab/variants/missing");

        Assert.Equal(HttpStatusCode.NotFound, unknownNode.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, badName.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknownId.StatusCode);
        using JsonDocument error = JsonDocument.Parse(await unknownNode.Content.ReadAsStringAsync());
        Assert.False(string.IsNullOrEmpty(error.RootElement.GetProperty("error").GetString()));
    }

    [Fact]
    public async Task Deleting_a_variant_answers_204()
    {
        using IHost host = await StartAsync(Healthy());
        HttpClient client = host.GetTestClient();
        HttpResponseMessage created = await client.PostAsync(
            "/api/model-lab/variants",
            Json("""{"node":"alpha","baseModel":"qwen2.5:7b","name":"hot","parameters":{}}"""));
        string id = JsonDocument.Parse(await created.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetString()!;

        HttpResponseMessage deleted = await client.DeleteAsync($"/api/model-lab/variants/{id}");

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
    }
}
