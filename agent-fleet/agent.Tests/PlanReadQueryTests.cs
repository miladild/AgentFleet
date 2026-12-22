using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

// The plan routes' optional query values: a run log the caller already holds is not sent again, and the list can be cut short.
public sealed class PlanReadQueryTests : PlanTestBase, IDisposable
{
    // The host's config and context record live apart from the plans. The context store keeps its database open through the
    // connection pool, so the folder's teardown closes those connections first.
    private readonly ScratchFolder _host = new("fleet-plan-read-", ScratchTeardown.ReleaseDatabases);

    public new void Dispose()
    {
        try
        {
            _host.Dispose();
        }
        finally
        {
            base.Dispose();
        }
    }

    private async Task<WebApplication> StartAsync()
    {
        string root = _host;
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["FLEET_CONFIG_PATH"] = Path.Combine(root, "fleet.config.json"),
            ["FLEET_CONTEXTS_DIR"] = Path.Combine(root, "contexts"),
            ["FLEET_SESSIONS_DIR"] = Path.Combine(root, "sessions")
        }).Build();
        var contextStore = new FleetContextStore(configuration);
        var tools = new PlanTools(Store, TestDoubles.Valid, (command, _, _) => Task.FromResult(TestDoubles.Pass(command)));
        PlanRunner runner = new PlanRunnerBuilder(Store).WithAgent(new FakeStepAgent((_, _, _) => Task.FromResult("unused"))).Build();
        var configStore = new FleetConfigStore(configuration);

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        WebApplication app = builder.Build();
        PlanEndpoints.Map(app, new PlanEndpointServices(Store, runner, FleetOptions.Load(configuration, configStore),
            new PlanSubmitServices(Store, tools.Proposer, configStore, contextStore,
                new FleetContextJournal(contextStore, new FleetRequestContext(), NullLogger.Instance))));
        await app.StartAsync();
        return app;
    }

    // The mark as the web page makes it, from the text of the answer.
    private static string MarkOf(JsonElement events)
    {
        JsonElement first = events[0], last = events[events.GetArrayLength() - 1];
        return $"{events.GetArrayLength()}|{first.GetProperty("atUtc").GetString()}|{last.GetProperty("atUtc").GetString()}|{last.GetProperty("kind").GetString()}";
    }

    [Fact]
    public async Task The_run_log_is_left_out_only_while_it_is_the_one_the_caller_holds()
    {
        var at = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        PlanRecord plan = Store.Update(NewPlan(Step("one")).Id, current => current with
        {
            Events =
            [
                new PlanRunEvent(at, 1, 1, "first", null, null, "d"),
                new PlanRunEvent(at.AddTicks(1234500), 1, 1, "last", null, null, "d")
            ]
        })!;
        await using WebApplication app = await StartAsync();
        HttpClient client = app.GetTestClient();

        using JsonDocument full = JsonDocument.Parse(await client.GetStringAsync($"/api/plans/{plan.Id}"));
        string mark = MarkOf(full.RootElement.GetProperty("events"));

        using HttpResponseMessage held = await client.GetAsync($"/api/plans/{plan.Id}?seen={Uri.EscapeDataString(mark)}");
        using JsonDocument without = JsonDocument.Parse(await held.Content.ReadAsStringAsync());
        Assert.True(held.Headers.Contains(PlanEndpoints.RunLogUnchangedHeader));
        Assert.Equal(JsonValueKind.Null, without.RootElement.GetProperty("events").ValueKind);
        Assert.Equal(plan.Title, without.RootElement.GetProperty("title").GetString());

        using HttpResponseMessage changed = await client.GetAsync($"/api/plans/{plan.Id}?seen=1%7Cx%7Cx%7Cx");
        using JsonDocument with = JsonDocument.Parse(await changed.Content.ReadAsStringAsync());
        Assert.False(changed.Headers.Contains(PlanEndpoints.RunLogUnchangedHeader));
        Assert.Equal(2, with.RootElement.GetProperty("events").GetArrayLength());
    }

    [Fact]
    public async Task The_list_holds_every_plan_unless_a_limit_is_given()
    {
        NewPlan(Step("one"));
        NewPlan(Step("two"));
        await using WebApplication app = await StartAsync();
        HttpClient client = app.GetTestClient();

        using JsonDocument all = JsonDocument.Parse(await client.GetStringAsync("/api/plans"));
        using JsonDocument one = JsonDocument.Parse(await client.GetStringAsync("/api/plans?limit=1"));

        Assert.Equal(2, all.RootElement.GetArrayLength());
        Assert.Equal(1, one.RootElement.GetArrayLength());
    }
}
