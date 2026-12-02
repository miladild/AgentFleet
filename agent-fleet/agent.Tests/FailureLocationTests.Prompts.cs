namespace AgentFleet.Tests;

public sealed partial class FailureLocationTests
{
    [Fact]
    public void The_follow_up_and_the_retry_prompt_both_say_where_the_output_points()
    {
        var step = new PlanStep(1, "fix it", "detail", ["src/semver.js"], "node --test", "standard", StepStatus.Running, null, 1, null, null);
        var plan = new PlanRecord("0123456789abcdef0123456789abcdef", "t", "Fix the widget", PlanStatus.Running, null, [], [], [], null, null,
            [step], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null) with { WorkingDirectory = _root };
        string failure = "TypeError: Cannot read properties of undefined\n    at validate (C:\\x\\project\\src\\semver.js:4:28)";
        const string line = "- src/semver.js line 4: const ids = prerelease.split('.');";

        string followUp = RepairMessages.Build(plan, step, new RepairSubject(failure, 2), new RoundComparison([], [], SameOutput: false, ChangedFiles: null));
        string retry = PlanPromptComposition.BuildPrompt(plan, step, 2, failure);

        foreach (string message in new[] { followUp, retry })
        {
            Assert.Contains(line, message);
            Assert.True(message.IndexOf(line, StringComparison.Ordinal) > message.IndexOf("semver.js:4:28", StringComparison.Ordinal), "after the failure it is about");
        }

        string without = RepairMessages.Build(plan with { WorkingDirectory = null }, step, new RepairSubject(failure, 2), new RoundComparison([], [], SameOutput: false, ChangedFiles: null));
        Assert.DoesNotContain("Where it failed", without);
    }
}
