using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

public sealed partial class WorkerWorkspaceTests : PlanTestBase
{
    private sealed class FakeFileAccess : IWorkerWorkspaceFileAccess
    {
        public Dictionary<string, string> Files { get; } = new(StringComparer.Ordinal);
        public int Writes { get; private set; }
        public bool Exists(string path) => Files.ContainsKey(path);
        public Task<string> ReadTextAsync(string path, CancellationToken cancellationToken) => Task.FromResult(Files[path]);
        public void CreateDirectoryTree(string path) { }
        public Task WriteTextAsync(string path, string content, CancellationToken cancellationToken)
        {
            Writes++;
            Files[path] = content;
            return Task.CompletedTask;
        }
    }

    private static WorkerWorkspaceSession FakeSession(FakeFileAccess files) => new(new WorkerSessionSetup("worker-test",
        new FleetWorkerWorkspaceConfig("worker.example.test", "fleet-test", "C:/fleet-test/key", "SHA256:synthetic-host-key",
            "/tmp/fleet-test/workspaces", "linux"),
        "C:/fleet-test/project", TimeSpan.FromSeconds(1)), NullLogger.Instance, fileAccess: files);
}
