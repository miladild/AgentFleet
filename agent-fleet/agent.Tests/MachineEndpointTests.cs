using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace AgentFleet.Tests;

/// <summary>The machines route: its JSON shape, and that it takes nothing that could name another address.</summary>
public sealed class MachineEndpointTests
{
    private static async Task<IHost> StartAsync(MachineInventory inventory) =>
        await new HostBuilder()
            .ConfigureWebHost(web => web
                .UseTestServer()
                .ConfigureServices(services => services.AddRouting())
                .Configure(app =>
                {
                    RequestGuard.Use(app, []);
                    app.UseRouting();
                    app.UseEndpoints(endpoints => MachineEndpoints.Map(endpoints, inventory));
                }))
            .StartAsync();

    private static MachineInventory Inventory(ReplyHandler ollama) => new(new MachineInventorySeams(
        () => [new FleetNodeDefinition("worker", new Uri("http://worker-a.example.test:11434/v1"), "mid:14b", "test", FleetTiers.Standard, false, false)],
        TestHttpClientFactory.Shared(ollama),
        "model-list",
        new RefusingShells(),
        _ => throw new InvalidOperationException("not this computer"),
        _ => false,
        TimeProvider.System));

    [Fact]
    public async Task The_machines_come_back_as_camel_case_json_with_their_models_and_hardware()
    {
        var ollama = ReplyHandler.Fixed("""{"models":[{"name":"mid:14b","size":9000000000,"details":{"parameter_size":"14B","quantization_level":"Q4_K_M"}}]}""");
        using IHost host = await StartAsync(Inventory(ollama));

        using HttpResponseMessage response = await host.GetTestClient().GetAsync("/api/machines");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        JsonElement machine = document.RootElement.GetProperty("machines")[0];
        Assert.Equal("worker", machine.GetProperty("id").GetString());
        Assert.True(machine.GetProperty("reachable").GetBoolean());
        JsonElement model = machine.GetProperty("models")[0];
        Assert.Equal("mid:14b", model.GetProperty("name").GetString());
        Assert.Equal(9_000_000_000, model.GetProperty("sizeBytes").GetInt64());
        Assert.Equal("14B", model.GetProperty("parameterSize").GetString());
        Assert.Equal("worker", model.GetProperty("usedBy")[0].GetString());
        Assert.Equal("unknown", machine.GetProperty("hardware").GetProperty("state").GetString());
    }

    [Fact]
    public async Task An_address_in_the_query_is_ignored_and_only_configured_machines_are_asked()
    {
        var ollama = ReplyHandler.Fixed("""{"models":[]}""");
        using IHost host = await StartAsync(Inventory(ollama));

        using HttpResponseMessage response = await host.GetTestClient().GetAsync("/api/machines?url=http://203.0.113.9:11434&host=203.0.113.9&refresh=true");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.All(ollama.Requests, uri => Assert.Equal("worker-a.example.test", uri!.Host));
    }

    private sealed class RefusingShells : IWorkspaceShellFactory
    {
        public Task<IRemoteShell> OpenAsync(FleetWorkerWorkspaceConfig workspace, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("no SSH expected");
    }
}
