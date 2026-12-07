namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTestsHealing : PlanRunnerTestBase
{
    private const string BuildAndTest = """{"scripts":{"dev":"tsx watch src/index.ts","build":"tsc","test":"node --test"}}""";

    private PlanRecord HealPlan(string verify, string? healChecks = null, string scope = PlanRecoveryScope.AllowHubRescue, string? machine = null,
        string[]? files = null)
    {
        PlanRecord plan = Store.Create(new PlanDraft("Heal", "Make the project work", ProjectDirectory, ["a"], ["q?"], ["r"], null, null,
            [new PlanStepInput("Run the project", "Make it work", files ?? [], verify, "standard")]));
        if (machine is not null)
        {
            plan = Store.SelectMachine(plan.Id, 1, machine, out string? error)!;
            Assert.Null(error);
        }

        return Store.Approve(plan.Id, recoveryScope: scope, healChecks: healChecks, autoRetries: 0, review: PlanSecondOpinion.Off)!;
    }

    private static FakeStepAgent Healer(Func<FakeAuditCall, StepAgentReply> auditor) =>
        new((_, _, _) => Task.FromResult("Did the work."))
        {
            Auditor = auditor
        };
}
