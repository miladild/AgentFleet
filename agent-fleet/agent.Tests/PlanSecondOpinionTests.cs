using System.Text.Json;

namespace AgentFleet.Tests;

// Second-opinion behaviour, split by idea: this file holds the evidence labels and the reviewer's read-only policy.
// Verdicts.cs covers what a review answer does to a step, Reviewers.cs which machine is asked, Skipped.cs when no review happens,
// and Support.cs the shared fleet, repair-tool and fake-agent setup.
public sealed partial class PlanSecondOpinionTests : PlanTestBase
{
    [Fact]
    public void Evidence_uses_stable_kebab_case_values()
    {
        Assert.Equal("\"own-check-only\"", JsonSerializer.Serialize(PlanEvidence.OwnCheckOnly));
        Assert.Equal("\"second-opinion-agreed\"", JsonSerializer.Serialize(PlanEvidence.SecondOpinionAgreed));
    }

    [Fact]
    public void The_reviewer_can_only_read()
    {
        // Can offer read tools
        Assert.True(PlanRunnerToolPolicy.Offers("read_file", true, PlanRunnerToolPolicy.StepReviewRole));
        Assert.True(PlanRunnerToolPolicy.Offers("list_directory", true, PlanRunnerToolPolicy.StepReviewRole));
        Assert.True(PlanRunnerToolPolicy.Offers("find_files", true, PlanRunnerToolPolicy.StepReviewRole));
        Assert.True(PlanRunnerToolPolicy.Offers("search_files", true, PlanRunnerToolPolicy.StepReviewRole));
        Assert.True(PlanRunnerToolPolicy.Offers("project_overview", true, PlanRunnerToolPolicy.StepReviewRole));

        // Cannot offer write tools
        Assert.False(PlanRunnerToolPolicy.Offers("write_file", true, PlanRunnerToolPolicy.StepReviewRole));
        Assert.False(PlanRunnerToolPolicy.Offers("edit_file", true, PlanRunnerToolPolicy.StepReviewRole));
        Assert.False(PlanRunnerToolPolicy.Offers("run_command", true, PlanRunnerToolPolicy.StepReviewRole));
        Assert.False(PlanRunnerToolPolicy.Offers("run_git_command", true, PlanRunnerToolPolicy.StepReviewRole));
        Assert.False(PlanRunnerToolPolicy.Offers("report_blocker", true, PlanRunnerToolPolicy.StepReviewRole));
        Assert.False(PlanRunnerToolPolicy.Offers("propose_check", true, PlanRunnerToolPolicy.StepReviewRole));

        // Refusal messages
        Assert.Null(PlanRunnerToolPolicy.Refusal("read_file", null, PlanRunnerToolPolicy.StepReviewRole));
        Assert.NotNull(PlanRunnerToolPolicy.Refusal("run_command", "dir", PlanRunnerToolPolicy.StepReviewRole));
    }
}
