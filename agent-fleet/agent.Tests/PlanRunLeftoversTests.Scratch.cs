namespace AgentFleet.Tests;

/// <summary>
/// Scratch files a worker's own trial runs leave in the project during a step are removed when the step passes: new files under a
/// tmp or temp folder, and debug or numbered test files. Any other new file the plan does not name is only reported, as before.
/// </summary>
public sealed partial class PlanRunLeftoversTests
{
    [Fact]
    public async Task A_scratch_looking_file_that_a_step_lists_is_kept()
    {
        string repo = Repository();
        PlanRecord plan = Store.Approve(Store.Create(TestPlans.Draft("Plan", "goal", repo,
            [new PlanStepInput("edit a", "detail", ["a.txt"], "check", "standard"),
             new PlanStepInput("later", "detail", [".tmp-keep/fixture.json", "debug.json"], "check", "standard")])).Id)!;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            File.WriteAllText(Path.Combine(repo, "a.txt"), "new a");
            Directory.CreateDirectory(Path.Combine(repo, ".tmp-keep"));
            File.WriteAllText(Path.Combine(repo, ".tmp-keep", "fixture.json"), "{}");
            File.WriteAllText(Path.Combine(repo, "debug.json"), "{}");
            return Task.FromResult("Changed a.");
        });

        await Runner(agent, (_, _) => Pass).RunPlanAsync(plan.Id, default);

        Assert.True(File.Exists(Path.Combine(repo, ".tmp-keep", "fixture.json")));
        Assert.True(File.Exists(Path.Combine(repo, "debug.json")));
        Assert.DoesNotContain(Store.Get(plan.Id)!.Events!, runEvent => runEvent.Kind == RunEventKind.LeftoversRemoved);
    }

    [Fact]
    public async Task Scratch_files_made_during_a_passing_step_are_removed_and_other_new_files_are_still_asked_about()
    {
        string repo = Repository();
        File.WriteAllText(Path.Combine(repo, "debug-old.txt"), "committed earlier");
        TestGit.CommitAll(repo);
        PlanRecord plan = OnePlan(repo, "a.txt");
        int round = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            round++;
            File.WriteAllText(Path.Combine(repo, "a.txt"), $"new {round}");
            if (round == 1)
            {
                Directory.CreateDirectory(Path.Combine(repo, ".tmp-alerts-tests"));
                File.WriteAllText(Path.Combine(repo, ".tmp-alerts-tests", "alerts-one.json"), "{}");
                File.WriteAllText(Path.Combine(repo, "debug.json"), "{}");
                File.WriteAllText(Path.Combine(repo, "test3.json"), "{}");
                Directory.CreateDirectory(Path.Combine(repo, "src"));
                File.WriteAllText(Path.Combine(repo, "src", "helper.ts"), "export {}");
            }
            else
            {
                File.Delete(Path.Combine(repo, "src", "helper.ts"));
            }

            return Task.FromResult("Changed a.");
        });

        await Runner(agent, (_, _) => Pass).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.False(Directory.Exists(Path.Combine(repo, ".tmp-alerts-tests")));
        Assert.False(File.Exists(Path.Combine(repo, "debug.json")));
        Assert.False(File.Exists(Path.Combine(repo, "test3.json")));
        Assert.True(File.Exists(Path.Combine(repo, "debug-old.txt")), "a file that existed before the step is never removed");
        PlanRunEvent removal = Assert.Single(after.Events!, runEvent => runEvent.Kind == RunEventKind.LeftoversRemoved);
        Assert.Contains(".tmp-alerts-tests/alerts-one.json", removal.ChangedFiles!, StringComparer.Ordinal);
        Assert.Contains("debug.json", removal.ChangedFiles!, StringComparer.Ordinal);
        PlanRunEvent asked = Assert.Single(after.Events!, runEvent => runEvent.Kind == UnlistedKind);
        Assert.Equal(["src/helper.ts"], asked.ChangedFiles!);
    }
}
