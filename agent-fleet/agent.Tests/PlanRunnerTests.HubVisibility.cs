namespace AgentFleet.Tests;

public sealed class PlanRunnerTestsHubVisibility : PlanRunnerTestBase
{
    [Fact]
    public async Task A_hub_step_without_frozen_tests_that_searches_inside_dependency_and_git_folders_sees_nothing_of_them()
    {
        string project = NewGitProject();
        await ScratchProject.RunAsync(project, async () =>
        {
            WriteProjectFile(project, "node_modules/pkg/index.js", "const TOKEN = 1;\n");
            WriteProjectFile(project, ".git/extra-notes", "TOKEN\n");
            PlanRecord plan = ApprovedPlan(new PlanStepInput("Add the module", "Write the module", ["src/module.js"], "npm test", "standard"));
            Store.Update(plan.Id, current => current with { WorkingDirectory = project });
            var seen = new List<string>();
            var agent = new FakeStepAgent((_, _, _) =>
            {
                seen.Add(HubWorkspaceTools.Instance.FindFiles("**/*", Path.Combine(project, "node_modules")));
                seen.Add(HubWorkspaceTools.Instance.SearchFiles("TOKEN", Path.Combine(project, "node_modules"), null, null));
                seen.Add(HubWorkspaceTools.Instance.SearchFiles("TOKEN", Path.Combine(project, ".git"), null, null));
                WriteProjectFile(project, "src/module.js", "export const x = 1;\n");
                return Task.FromResult("Done.");
            });

            await Runner(agent, Pass).RunPlanAsync(plan.Id, default);

            Assert.True(seen.Count >= 3);
            Assert.StartsWith("No files matching", seen[0]);
            Assert.StartsWith("No matches", seen[1]);
            Assert.StartsWith("No matches", seen[2]);
            Assert.Null(HubVisibilityScope.Current);
        });
    }
}
