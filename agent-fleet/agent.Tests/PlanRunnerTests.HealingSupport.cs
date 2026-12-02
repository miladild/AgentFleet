namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTests
{
    private const string BuildOnly = """{"scripts":{"dev":"tsx watch src/index.ts","build":"tsc"}}""";
    private const string BuildAndTest = """{"scripts":{"dev":"tsx watch src/index.ts","build":"tsc","test":"node --test"}}""";

    private const string ParserError =
        "Exit code: 1\n--- stdout ---\n\n--- stderr ---\nAt line:1 char:15\n+ npm run build && npm test\n+               ~~\n" +
        "The token '&&' is not a valid statement separator in this version.\n    + CategoryInfo          : ParserError: (:) [], ParentContainsErrorRecordException";

    private void WriteProject(string packageJson, params string[] otherFiles)
    {
        File.WriteAllText(Path.Combine(ProjectDirectory, "package.json"), packageJson);
        foreach (string file in otherFiles)
        {
            File.WriteAllText(Path.Combine(ProjectDirectory, file), "x");
        }
    }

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
