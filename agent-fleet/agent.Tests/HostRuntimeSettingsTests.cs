using System.Text.Json;

namespace AgentFleet.Tests;

/// <summary>The runtime settings the backend is built with.</summary>
public sealed class HostRuntimeSettingsTests
{
    [Fact]
    public void The_backend_runs_with_workstation_garbage_collection()
    {
        // The build puts the backend's runtime settings next to the tests, since they reference it.
        string path = Path.Combine(AppContext.BaseDirectory, "AgentFleet.runtimeconfig.json");

        using JsonDocument config = JsonDocument.Parse(File.ReadAllText(path));
        bool serverGc = config.RootElement.GetProperty("runtimeOptions").GetProperty("configProperties")
            .TryGetProperty("System.GC.Server", out JsonElement server) && server.GetBoolean();

        Assert.False(serverGc);
    }
}
