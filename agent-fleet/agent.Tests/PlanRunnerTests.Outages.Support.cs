using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTests
{
    private static async Task RunThenDeleteProjectAsync(string project, Func<Task> body)
    {
        try
        {
            await body();
        }
        finally
        {
            Directory.Delete(project, recursive: true);
        }
    }

    private Task SyncToHubRecordingPausesAsync(FakeWorkerWorkspaceSession worker, List<TimeSpan> delays) =>
        new MachineAssignment(Store, NullLogger.Instance, new PlanRunnerServices(), new PlanRunnerClock { DelayAsync = (delay, _) => { delays.Add(delay); return Task.CompletedTask; } })
            .SyncToHubWithReconnectAsync(worker, default);
}
