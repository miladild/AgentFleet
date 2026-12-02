using System.Text;

namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTests
{
    [Fact]
    public async Task A_correction_by_a_ruling_keeps_the_corrected_bytes_in_the_plan_storage()
    {
        string project = NewGitProject();
        await RunThenDeleteTreeAsync(project, async () =>
        {
            var setup = DisputePlan(project, TestsStep(), ImplementationStep("dotnet test"));
            var workspaces = new FakeWorkerWorkspaceManager(new WorkerWorkspaceRecoveryAnalysis([], [], []));
            var budget = new RulingBudget(1, _ => new StepAgentReply(TestWrongRuling, 0, false));
            var fake = DisputingImplementer(project, message => message == 0, budget);
            await FrozenRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health, CheckReadsTheTestFile(project, "CORRECTED"))
                .RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            PlanFrozenTestFile file = Assert.Single(Assert.Single(after.FrozenTests!).Files);
            Assert.Equal(Sha256Upper(CorrectedTest), file.Sha256);
            Assert.Equal(CorrectedTest, Encoding.UTF8.GetString(Store.ReadFrozenContent(setup.Plan.Id, file.Sha256)!));
        });
    }
}
