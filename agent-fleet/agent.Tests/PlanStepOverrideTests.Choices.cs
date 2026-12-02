namespace AgentFleet.Tests;

public sealed partial class PlanStepOverrideTests
{
    [Fact]
    public void A_plan_file_can_give_a_step_its_own_retries_rescue_and_review()
    {
        string file = Path.Combine(ProjectDirectory, "PLAN.md");
        string content = $"""
# Test Plan

Working directory: `{ProjectDirectory}`

## Step 1: With overrides

- Tier: standard
- Retries: 0
- Rescue: worker-only
- Review: off
- Files: `a.txt`
- Check: check

Do step 1.

## Step 2: Without overrides

- Tier: standard
- Files: `b.txt`
- Check: check

Do step 2.
""";
        File.WriteAllText(file, content);

        PlanFileContent plan = PlanFile.Read(file);

        Assert.Equal(2, plan.Steps.Count);

        PlanStepInput first = plan.Steps[0];
        Assert.Equal(0, first.Retries);
        Assert.Equal("worker-only", first.Rescue);
        Assert.Equal("off", first.Review);

        PlanStepInput second = plan.Steps[1];
        Assert.Null(second.Retries);
        Assert.Null(second.Rescue);
        Assert.Null(second.Review);

        // Invalid retries becomes null
        string fileInvalid = Path.Combine(ProjectDirectory, "PLAN2.md");
        string contentInvalid = """
# Test Plan

## Step 1: Invalid retries

- Tier: standard
- Retries: lots
- Files: `a.txt`
- Check: check

Do it.
""";
        File.WriteAllText(fileInvalid, contentInvalid);

        PlanFileContent planInvalid = PlanFile.Read(fileInvalid);
        Assert.Null(planInvalid.Steps[0].Retries);
    }

    [Fact]
    public void A_step_keeps_its_own_choices_clamped_and_normalised()
    {
        string file = Path.Combine(ProjectDirectory, "a.txt");
        File.WriteAllText(file, "content");

        PlanRecord plan = Store.Create(new PlanDraft("Test", "goal", ProjectDirectory, ["a"], ["q"], ["r"], null, null,
            [
                new PlanStepInput("step1", "detail", ["a.txt"], "check", "standard",
                    Retries: 9, Rescue: "WORKER-ONLY", Review: "Off"),
                new PlanStepInput("step2", "detail", ["a.txt"], "check", "standard",
                    Retries: -3, Rescue: "banana", Review: "maybe")
            ], PlanRecoveryScope.WorkerOnly));

        PlanStep step1 = plan.Steps[0];
        Assert.Equal(5, step1.AutoRetries);  // Clamped from 9
        Assert.Equal("worker-only", step1.Rescue);  // Normalized from "WORKER-ONLY"
        Assert.Equal("off", step1.Review);  // Normalized from "Off"

        PlanStep step2 = plan.Steps[1];
        Assert.Equal(0, step2.AutoRetries);  // Clamped from -3
        Assert.Null(step2.Rescue);  // Invalid "banana" becomes null
        Assert.Null(step2.Review);  // Invalid "maybe" becomes null
    }
}
