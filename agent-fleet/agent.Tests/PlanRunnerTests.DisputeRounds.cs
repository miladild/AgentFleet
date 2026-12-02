using System.Security.Cryptography;

namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTests
{
    [Fact]
    public async Task A_correction_is_not_undone_by_rolling_back_to_a_checkpoint_taken_before_it()
    {
        await WithGitProjectAsync(async project =>
        {
            var setup = DisputeWithTests(project);
            var workspaces = NoWorkspaceRecovery();
            var budget = new RulingBudget(1, _ => new StepAgentReply(TestWrongRuling, 0, false));
            var fake = DisputingImplementer(project, message => message == 0, budget);
            // Round 1 fails one test, round 2 fails two (worse than round 1, so the runner would undo it), round 3 passes.
            await FrozenRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health, command =>
            {
                if (command != "dotnet test") return BuildPassOutput;
                string source = File.ReadAllText(Path.Combine(project, "src", "limit.cs"));
                if (source.Contains("version 4", StringComparison.Ordinal)) return File.ReadAllText(Path.Combine(project, "tests", "LimitTests.cs")).Contains("CORRECTED", StringComparison.Ordinal) ? TestsPassOutput : TestsFailOutput;
                return source.Contains("version 3", StringComparison.Ordinal) ? TestsFailOutput + "\nFailed Limits.second_case [1 ms]" : TestsFailOutput;
            }).RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(PlanStatus.Done, after.Status);
            Assert.Equal(CorrectedTest, File.ReadAllText(Path.Combine(project, "tests", "LimitTests.cs")));
            Assert.DoesNotContain(after.Events!, e => e.Kind == RunEventKind.RoundRolledBack);
        });
    }

    [Fact]
    public async Task The_next_round_is_staged_with_the_plan_after_a_correction_so_its_frozen_hash_is_the_corrected_one()
    {
        await WithGitProjectAsync(async project =>
        {
            var setup = DisputeWithTests(project);
            var workspaces = NoWorkspaceRecovery();
            var budget = new RulingBudget(1, _ => new StepAgentReply(TestWrongRuling, 0, false));
            var fake = DisputingImplementer(project, message => message == 0, budget);
            await FrozenRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health, CheckReadsTheTestFile(project, "CORRECTED"))
                .RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            var staged = workspaces.StagedWith.Where(entry => entry.Step.Id == 2).ToArray();
            Assert.Equal(2, staged.Length);
            Assert.Equal(Sha256Upper(WrongTest), Assert.Single(Assert.Single(staged[0].Plan.FrozenTests!).Files).Sha256);
            string hubHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(project, "tests", "LimitTests.cs"))));
            Assert.Equal(hubHash, Assert.Single(Assert.Single(staged[1].Plan.FrozenTests!).Files).Sha256);
        });
    }

    [Fact]
    public async Task A_correction_on_the_last_round_of_a_rung_gives_the_rung_its_full_rounds_again()
    {
        await WithGitProjectAsync(async project =>
        {
            var setup = DisputeWithTests(project);
            var workspaces = NoWorkspaceRecovery();
            var budget = new RulingBudget(1, _ => new StepAgentReply(TestWrongRuling, 0, false));
            var fake = DisputingImplementer(project, message => message == 1, budget);
            // The check never passes, so the step keeps climbing once a rung has had its rounds.
            await FrozenRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health, CheckReadsTheTestFile(project, "NEVER"))
                .RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            PlanRunEvent[] rounds = after.Events!.Where(e => e.StepId == 2 && e.Kind == RunEventKind.RoundClassified).Take(4).ToArray();
            Assert.Equal(4, rounds.Length);
            Assert.Equal([1, 1, 1, 1], rounds.Select(e => e.Rung ?? -1));
            Assert.Equal([1, 2, 1, 2], rounds.Select(e => e.Round ?? -1));
            Assert.Equal(1, budget.Calls);
        });
    }
}
