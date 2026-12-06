using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace AgentFleet.Tests;

public sealed partial class WeeklyFitProbeTests
{
    /// <summary>The host owns the weekly service: one shared instance, started with the host and stopped with it.</summary>
    [Fact]
    public async Task The_host_starts_and_stops_the_one_weekly_service_that_is_registered()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["FLEET_CONFIG_PATH"] = Path.Combine(_directory, "fleet.config.json"),
            ["FLEET_PLANS_DIR"] = Path.Combine(_directory, "plans"),
            ["FLEET_LAB_DIR"] = Path.Combine(_directory, "lab")
        });
        FleetConfigStore store = builder.AddFleetCoreServices().ConfigStore;
        builder.AddFleetHttpClients();
        builder.AddFleetRuntimeServices(store);
        await using WebApplication app = builder.Build();

        WeeklyFitProbeService weekly = app.Services.GetRequiredService<WeeklyFitProbeService>();
        Assert.Same(weekly, app.Services.GetServices<IHostedService>().OfType<WeeklyFitProbeService>().Single());
        Assert.Null(weekly.ExecuteTask);

        await app.StartAsync();
        Assert.NotNull(weekly.ExecuteTask);
        Assert.False(weekly.ExecuteTask.IsCompleted);

        await app.StopAsync();
        Assert.True(weekly.ExecuteTask.IsCompleted);
    }
}
