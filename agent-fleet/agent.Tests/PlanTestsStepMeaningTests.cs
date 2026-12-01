namespace AgentFleet.Tests;

// The two meanings of "a tests step" as the code reads them: the kind alone (PlanTestsSteps.IsTestsKind), and the kind while
// test-first is on (PlanRunnerOptions.IsTestFirstTestsStep). With test-first off, only the kind-only check holds.
public sealed class PlanTestsStepMeaningTests : PlanTestBase
{
    private const string Command = "node --import tsx --test test/x.test.ts";

    private static PlanStepInput TestsStep() => new("Write x tests", "Cover x", ["test/x.test.ts"], Command, "standard", Kind: "tests");

    private static PlanStepInput CodeStep(string file = "src/app.ts") => new($"Change {file}", "Detail", [file], Command, "standard");

    [Fact]
    public void With_test_first_off_a_tests_kind_step_is_not_the_test_first_tests_step_but_it_is_of_the_tests_kind()
    {
        PlanRecord plan = NewPlan(TestsStep(), CodeStep());
        var options = new PlanRunnerOptions();

        Assert.Equal(TestFirstMode.Off, options.TestFirst);
        Assert.False(options.IsTestFirstTestsStep(plan.Steps[0]));
        Assert.True(PlanTestsSteps.IsTestsKind(plan.Steps[0]));
    }

    [Fact]
    public void With_test_first_on_a_tests_kind_step_is_the_test_first_tests_step_too()
    {
        PlanRecord plan = NewPlan(TestsStep(), CodeStep());
        var options = new PlanRunnerOptions { TestFirst = TestFirstMode.On };

        Assert.True(options.IsTestFirstTestsStep(plan.Steps[0]));
        Assert.True(PlanTestsSteps.IsTestsKind(plan.Steps[0]));
    }

    [Fact]
    public void A_step_of_another_kind_is_neither_meaning_in_either_mode()
    {
        PlanRecord plan = NewPlan(CodeStep());

        foreach (TestFirstMode mode in new[] { TestFirstMode.Off, TestFirstMode.On })
        {
            var options = new PlanRunnerOptions { TestFirst = mode };
            Assert.False(options.IsTestFirstTestsStep(plan.Steps[0]));
            Assert.False(PlanTestsSteps.IsTestsKind(plan.Steps[0]));
        }
    }

    [Fact]
    public void A_step_with_no_kind_is_not_a_tests_step()
    {
        PlanRecord plan = NewPlan(CodeStep());
        PlanStep step = plan.Steps[0] with { Kind = null };

        Assert.False(PlanTestsSteps.IsTestsKind(step));
        Assert.False(new PlanRunnerOptions { TestFirst = TestFirstMode.On }.IsTestFirstTestsStep(step));
    }

    [Fact]
    public void The_implementation_step_choice_skips_a_tests_kind_step_with_test_first_off()
    {
        // A tests-kind step that names a code file and runs the same command: the kind alone keeps it out of the choice.
        var testsWithCode = new PlanStepInput("Tests that touch the app", "Detail", ["src/app.ts"], Command, "standard", Kind: "tests");
        PlanRecord plan = NewPlan(testsWithCode, CodeStep("src/app.ts"));
        var set = new PlanFrozenTestSet(0, Command, [new PlanFrozenTestFile("test/x.test.ts", "00")]);

        Assert.Same(plan.Steps[1], FrozenTestKeeper.ImplementationStepFor(plan.Steps, set));
    }
}
