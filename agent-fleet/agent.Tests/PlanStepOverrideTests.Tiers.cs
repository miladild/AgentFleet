namespace AgentFleet.Tests;

public sealed partial class PlanStepOverrideTests
{
    [Theory]
    [InlineData("light", 3, "standard")]
    [InlineData("light", 5, "standard")]
    [InlineData("light", 2, "light")]
    [InlineData("light", 0, "light")]
    [InlineData("standard", 5, "standard")]
    [InlineData("heavy", 4, "heavy")]
    public void A_light_step_that_names_more_than_two_files_is_raised_to_standard(string tier, int fileCount, string expectedTier)
    {
        string project = ProjectDirectory;
        var files = Enumerable.Range(1, fileCount).Select(i => $"file{i}.txt").ToList();

        foreach (string file in files)
        {
            File.WriteAllText(Path.Combine(project, file), "content");
        }

        PlanRecord plan = Store.Create(new PlanDraft("Test", "goal", project, ["a"], ["q"], ["r"], null, null,
            [new PlanStepInput("step", "detail", files.ToArray(), "check", tier)
            ], PlanRecoveryScope.WorkerOnly));

        PlanStep step = plan.Steps[0];
        Assert.Equal(expectedTier, step.Tier);

        if (tier == "light" && fileCount > 2)
        {
            Assert.NotNull(step.Note);
            Assert.StartsWith("Raised from the light tier to standard", step.Note);
        }
        else
        {
            Assert.Null(step.Note);
        }
    }
}
