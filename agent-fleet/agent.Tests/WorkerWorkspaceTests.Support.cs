using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

public sealed partial class WorkerWorkspaceTests : PlanTestBase
{
    private static WorkerWorkspaceSession FakeSession(InMemoryWorkerFiles files) => new(new WorkerSessionSetup("worker-test",
        new FleetWorkerWorkspaceConfig("worker.example.test", "fleet-test", "C:/fleet-test/key", "SHA256:synthetic-host-key",
            "/tmp/fleet-test/workspaces", "linux"),
        "C:/fleet-test/project", TimeSpan.FromSeconds(1)), NullLogger.Instance, fileAccess: files);
}
