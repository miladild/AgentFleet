using System.Security.Cryptography;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTestsOutages : PlanRunnerTestBase
{
    [Fact]
    public async Task A_worker_transport_staging_failure_waits_without_spending_an_attempt_until_deadline()
    {
        DateTimeOffset fakeNow = DateTimeOffset.UtcNow;
        string project = ScratchPaths.Unique("fleet-recovery-test-");
        string keyPath = Path.Combine(project, "worker-key.pem");
        Directory.CreateDirectory(project);
        using (RSA rsa = RSA.Create(2048)) File.WriteAllText(keyPath, rsa.ExportRSAPrivateKeyPem());
        File.WriteAllText(Path.Combine(project, "a.cs"), "class Sample { }");

        await ScratchProject.RunAsync(project, async () =>
        {
            IConfiguration configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["FLEET_CONFIG_PATH"] = Path.Combine(PlansDirectory, "staging-fleet.config.json")
                })
                .Build();
            var configStore = new FleetConfigStore(configuration);
            configStore.Save(configStore.Current with
            {
                Nodes =
                [
                    new FleetNodeConfig("hub", "http://hub.example.test/v1", "m", "hub", "heavy", Fallback: true),
                    new FleetNodeConfig("worker-a", "http://worker-a.example.test/v1", "m", "worker", "standard",
                        Workspace: new FleetWorkerWorkspaceConfig("127.0.0.1", "test-user", keyPath,
                            "SHA256:synthetic-host-key", "/tmp/fleet-test/workspaces", "linux", Port: 1))
                ]
            });
            FleetOptions options = FleetOptions.Load(configuration, configStore);
            PlanRecord plan = NewPlan(Step("stage on worker", tier: "standard"));
            plan = Store.Update(plan.Id, current => current with
            {
                WorkingDirectory = project,
                RunDeadlineUtc = fakeNow.AddSeconds(10)
            })!;
            plan = Store.SelectMachine(plan.Id, 1, "worker-a", out string? selectError)!;
            Assert.Null(selectError);
            plan = Store.Approve(plan.Id, autoRetries: 0)!;
            plan = Store.Update(plan.Id, current => current with { RunDeadlineUtc = fakeNow.AddSeconds(10) })!;

            var workspaces = new WorkerWorkspaceManager(options, NullLogger.Instance, TimeSpan.FromSeconds(1));
            var runner = new PlanRunnerBuilder(Store).WithAgent(FakeStepAgent.Replying()).WithFleetOptions(options).WithWorkers(workspaces)
                .WithTransientDelay(_ => TimeSpan.FromSeconds(10))
                .WithDelayAsync((delay, cancellationToken) => { cancellationToken.ThrowIfCancellationRequested(); fakeNow += delay; return Task.CompletedTask; })
                .WithUtcNow(() => fakeNow).Build();
            await runner.RunPlanAsync(plan.Id, default);

            PlanRecord after = Store.Get(plan.Id)!;
            Assert.Equal(PlanStatus.Blocked, after.Status);
            Assert.Equal(0, after.Steps[0].Attempts);
            Assert.Contains(after.Events!, runEvent => runEvent.Kind == RunEventKind.Waiting && runEvent.WorkspaceNode == "worker-a");
            Assert.Contains(after.Events!, runEvent => runEvent.Kind == RunEventKind.RunDeadlineExceeded);
            Assert.Contains(after.Events!, runEvent => runEvent.Kind == RunEventKind.RoundClassified && runEvent.FailureClass == nameof(FailureClass.Infra));
        });
    }
}
