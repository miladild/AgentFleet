namespace AgentFleet.Tests;

public sealed partial class PlanStepOverrideTests
{
    [Fact]
    public void The_plan_markdown_lists_a_steps_own_choices()
    {
        string file = Path.Combine(ProjectDirectory, "a.txt");
        File.WriteAllText(file, "content");

        PlanRecord planWithChoices = Store.Create(new PlanDraft("Test", "goal", ProjectDirectory, ["a"], ["q"], ["r"], null, null,
            [new PlanStepInput("step1", "detail", ["a.txt"], "check", "standard",
                Retries: 2, Rescue: "allow-hub-rescue", Review: "off")
            ], PlanRecoveryScope.AllowHubRescue));

        string markdown = FleetPlanStore.ToMarkdown(planWithChoices);
        Assert.Contains("- Retries: 2", markdown);
        Assert.Contains("- Rescue: allow-hub-rescue", markdown);
        Assert.Contains("- Review: off", markdown);

        // Plan without step-level choices should not have these lines
        PlanRecord planWithoutChoices = Store.Create(new PlanDraft("Test2", "goal", ProjectDirectory, ["a"], ["q"], ["r"], null, null,
            [new PlanStepInput("step1", "detail", ["a.txt"], "check", "standard")
            ], PlanRecoveryScope.AllowHubRescue));

        string markdownWithout = FleetPlanStore.ToMarkdown(planWithoutChoices);
        // Check that the step's section doesn't contain these three lines (they might be elsewhere like headers)
        string[] lines = markdownWithout.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
        int stepStart = Array.FindIndex(lines, l => l.Contains("1. step1"));
        int stepEnd = stepStart + 1;
        while (stepEnd < lines.Length && !lines[stepEnd].StartsWith("- ["))
        {
            stepEnd++;
        }
        string stepSection = string.Join("\n", lines[stepStart..stepEnd]);
        Assert.DoesNotContain("- Retries:", stepSection);
        Assert.DoesNotContain("- Rescue:", stepSection);
        Assert.DoesNotContain("- Review:", stepSection);
    }
}
