using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTestsOutages : PlanRunnerTestBase
{
    private Task SyncToHubRecordingPausesAsync(FakeWorkerWorkspaceSession worker, List<TimeSpan> delays) =>
        new MachineAssignment(Store, NullLogger.Instance, new PlanRunnerServices(), new PlanRunnerClock { DelayAsync = (delay, _) => { delays.Add(delay); return Task.CompletedTask; } })
            .SyncToHubWithReconnectAsync(worker, default);
}
