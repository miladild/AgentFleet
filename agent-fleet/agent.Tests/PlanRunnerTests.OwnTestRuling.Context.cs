namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTestsOwnTest : PlanRunnerTestBase
{
    [Fact]
    public async Task The_ruler_is_shown_the_steps_test_and_what_its_model_said()
    {
        string project = NewGitProject();
        await RunThenDeleteTreeAsync(project, async () =>
        {
            var setup = DisputePlan(project, StepWithItsOwnTest());
            var workspaces = CleanWorkspaces();
            string? asked = null;
            var budget = new RulingBudget(1, call =>
            {
                asked = call.Message;
                return new StepAgentReply(TestWrongRuling, 0, false);
            });
            var fake = WritesItsOwnTest(project, budget);
            await OwnTestRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health, CheckReadsTheTestFile(project, "CORRECTED"))
                .RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            Assert.NotNull(asked);
            Assert.Contains("a test file the model wrote in this step", asked);
            Assert.Contains("FILE: tests/LimitTests.cs", asked);
            Assert.Contains("Assert.Equal(1, Limit.Check(0))", asked);
            Assert.Contains("the provider in my test always returns the same price", asked);
            Assert.Contains("FILE: src/limit.cs", asked);
        });
    }

    [Fact]
    public async Task The_rulers_file_tools_read_a_project_relative_path_from_the_project_folder()
    {
        string project = NewGitProject();
        await RunThenDeleteTreeAsync(project, async () =>
        {
            var setup = DisputePlan(project, StepWithItsOwnTest());
            var workspaces = CleanWorkspaces();
            string? resolved = null;
            string? read = null;
            var budget = new RulingBudget(1, _ =>
            {
                // The prompt names files relative to the project; a read in the ruler's session must find them there.
                resolved = HubFileSystemTools.Resolve(LimitTestFile);
                read = HubFileSystemTools.ReadFileAsync(LimitTestFile, null, null, default).GetAwaiter().GetResult();
                return new StepAgentReply(TestWrongRuling, 0, false);
            });
            var fake = WritesItsOwnTest(project, budget);
            await OwnTestRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health, CheckReadsTheTestFile(project, "CORRECTED"))
                .RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            Assert.Equal(Path.GetFullPath(Path.Combine(project, LimitTestFile)), resolved);
            Assert.Equal(WrongTest, read);
            Assert.NotEqual(Path.GetFullPath(Path.Combine(project, LimitTestFile)), HubFileSystemTools.Resolve(LimitTestFile));
        });
    }

    [Fact]
    public void A_project_folder_scope_roots_relative_paths_and_leaves_absolute_ones_and_ends_with_its_scope()
    {
        string root = Path.Combine(Path.GetTempPath(), "fleet-root-test");
        string absolute = Path.Combine(Path.GetTempPath(), "elsewhere", "a.txt");
        string before = HubFileSystemTools.Resolve("src/a.ts");

        using (HubProjectFolderScope.Push(root))
        {
            Assert.Equal(Path.GetFullPath(Path.Combine(root, "src/a.ts")), HubFileSystemTools.Resolve("src/a.ts"));
            Assert.Equal(absolute, HubFileSystemTools.Resolve(absolute));
        }

        Assert.Equal(before, HubFileSystemTools.Resolve("src/a.ts"));
    }
}
