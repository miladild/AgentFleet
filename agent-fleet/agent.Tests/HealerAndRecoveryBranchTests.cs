using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

// Characterization of the check healer's branch where the audit finds the check sound: no replacement is proposed, so the
// check is left exactly as it was, nothing is recorded as a change, and the step is not parked for a check the audit cleared.
// These tests pin the current behaviour; they do not say it is the intended design.
public sealed class HealerAndRecoveryBranchTests : PlanTestBase
{
    private const string BuildOnly = """{"scripts":{"dev":"tsx watch src/index.ts","build":"tsc"}}""";

    // The project folder the checks run in: a package.json whose scripts are the ones the proposals name.
    private string ProjectDirectory
    {
        get
        {
            string directory = Path.Combine(PlansDirectory, "project");
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "package.json"), BuildOnly);
            return directory;
        }
    }

    private PlanRecord PlanWith(string verify)
    {
        PlanStepInput[] steps = [new PlanStepInput("Run the project", "Make it work", [], verify, "standard")];
        return Store.Create(new PlanDraft("Heal", "Make the project work", ProjectDirectory, ["a"], ["q?"], ["r"], null, null, steps));
    }

    private CheckHealer Healer(FakeStepAgent agent)
    {
        var core = new PlanRunnerCore(Store, new PlanTools(Store, TestDoubles.Valid, (command, _, _) => Task.FromResult(TestDoubles.Pass(command))),
            agent, NullLogger.Instance, new PlanRunnerOptions(), new PlanRunnerServices(), new PlanRunnerClock());
        return new CheckHealer(core, new StepParking(core, new PlanRunContexts(Store, null)));
    }

    private CheckHealer.HealRequest Request(PlanRecord plan, CheckDefect defect) =>
        new(plan, plan.Steps[0], 1, plan.Steps[0].Tier, 1, 1, defect, "output", null, "windows", null);

    [Fact]
    public async Task A_check_the_audit_finds_sound_is_left_alone_and_the_step_goes_on()
    {
        PlanRecord plan = PlanWith("npm run dev");
        FakeStepAgent agent = new((_, _, _) => Task.FromResult("Did the work."));
        CheckDefect shellProblem = new(CheckDefectKind.ShellSyntax, "PowerShell 5.1 has no && operator");

        HealOutcome outcome = await Healer(agent).HealCheckAsync(Request(plan, shellProblem), default);

        Assert.Equal(HealKind.Continue, outcome.Kind);
        Assert.Null(outcome.Reason);
        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal("npm run dev", after.Steps[0].Verify);
        Assert.Null(after.Steps[0].OriginalVerify);
        Assert.DoesNotContain(after.Events!, e => e.Kind == RunEventKind.CheckHealed);
        PlanRunEvent judged = Assert.Single(after.Events!, e => e.Kind == RunEventKind.CheckAudit && e.FailureClass == "NoDefect");
        Assert.StartsWith("The audit found no defect in the check: ", judged.Detail, StringComparison.Ordinal);
        Assert.Single(agent.Audits);
        Assert.Empty(agent.Calls);
    }

    [Fact]
    public async Task A_check_the_model_reported_as_broken_that_the_audit_finds_sound_is_not_parked_and_its_step_stays_pending()
    {
        PlanRecord plan = PlanWith("npm run dev");
        FakeStepAgent agent = new((_, _, _) => Task.FromResult("Did the work."));
        CheckDefect reported = new(CheckDefectKind.ReportedByModel, "the model said the check cannot pass");

        HealOutcome outcome = await Healer(agent).HealCheckAsync(Request(plan, reported), default);

        Assert.Equal(HealKind.Continue, outcome.Kind);
        PlanStep step = Store.Get(plan.Id)!.Steps[0];
        Assert.Equal(StepStatus.Pending, step.Status);
        Assert.Null(step.Note);
        Assert.Equal("npm run dev", step.Verify);
        Assert.Single(agent.Audits);
    }
}
