using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using static AgentFleet.Tests.TestDoubles;

namespace AgentFleet.Tests;

/// <summary>
/// A test run that a step's check starts can leave files in the project folder. The runner removes the files that run created,
/// right after the check, so the step is not sent back for them. Files a round wrote before the check, and any run that cannot be
/// told apart from the project (no git repository), keep the old rule: the extra round for files the plan does not name.
/// </summary>
public sealed partial class PlanRunLeftoversTests : PlanTestBase
{
    private static readonly string Pass = TestDoubles.Pass("check");
    private const string UnlistedKind = "unlisted-files";

    // A git repository with one committed file, so the runner's listings see real untracked files.
    private string Repository()
    {
        string repo = Path.Combine(PlansDirectory, "repo");
        TestGit.Init(repo);
        File.WriteAllText(Path.Combine(repo, "a.txt"), "old a");
        TestGit.CommitAll(repo);

        return repo;
    }

    // Git's own answer for the commands the runner sends to git, in the shape the runner reads: the listings see what a run really made.
    internal static string RunGit(string command, string? directory)
    {
        string[] arguments = command.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1..];
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true
        };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        using Process process = Process.Start(start)!;
        Task<string> error = process.StandardError.ReadToEndAsync();
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return $"Exit code: {process.ExitCode}\n--- stdout ---\n{output}--- stderr ---\n{error.Result}";
    }

    private PlanRunner Runner(FakeStepAgent agent, Func<string, string, string> verify) =>
        new PlanRunnerBuilder(Store).WithAgent(agent).WithTools(new PlanTools(Store, Valid, (command, directory, _) => Task.FromResult(
                command.StartsWith("git ", StringComparison.Ordinal) ? RunGit(command, directory) : verify(command, directory!))))
            .WithoutDelays().Build();

    private PlanRecord OnePlan(string folder, string file) =>
        Store.Approve(Store.Create(TestPlans.Draft("Plan", "goal", folder,
            [new PlanStepInput("edit a", "detail", [file], "check", "standard")])).Id)!;

    // What a check that runs tests leaves behind: ten files in a data folder, as one test run did.
    private static string WriteTenDataFiles(string folder)
    {
        Directory.CreateDirectory(Path.Combine(folder, "data"));
        for (int index = 0; index < 10; index++)
        {
            File.WriteAllText(Path.Combine(folder, "data", $"{index}.json"), "{}");
        }

        return Pass;
    }

    [Fact]
    public async Task A_check_that_writes_ten_files_passes_without_an_extra_round_and_the_files_are_removed()
    {
        string repo = Repository();
        PlanRecord plan = OnePlan(repo, "a.txt");
        var agent = new FakeStepAgent((_, _, _) =>
        {
            File.WriteAllText(Path.Combine(repo, "a.txt"), "new a");
            return Task.FromResult("Changed a.");
        });

        await Runner(agent, (_, folder) => WriteTenDataFiles(folder)).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Single(agent.Calls);
        Assert.False(Directory.Exists(Path.Combine(repo, "data")));
        Assert.Equal(0, after.Events!.Count(runEvent => runEvent.Kind == UnlistedKind));
        PlanRunEvent removal = Assert.Single(after.Events!, runEvent => runEvent.Kind == RunEventKind.LeftoversRemoved);
        Assert.Equal(10, removal.ChangedFiles?.Count);
        Assert.Contains("data/0.json", removal.ChangedFiles!, StringComparer.Ordinal);
        Assert.Contains(after.Events!, runEvent => runEvent.Kind == RunEventKind.StepDone && runEvent.Detail.Contains("data/0.json", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_file_the_round_wrote_before_the_check_is_kept_and_keeps_its_extra_round()
    {
        string repo = Repository();
        PlanRecord plan = OnePlan(repo, "a.txt");
        int round = 0;
        bool scratchKept = false;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            round++;
            File.WriteAllText(Path.Combine(repo, "a.txt"), $"new {round}");
            if (round == 1)
            {
                File.WriteAllText(Path.Combine(repo, "scratch.js"), "try it");
            }
            else
            {
                scratchKept = File.Exists(Path.Combine(repo, "scratch.js"));
                File.Delete(Path.Combine(repo, "scratch.js"));
            }

            return Task.FromResult("Changed a.");
        });

        await Runner(agent, (_, folder) => WriteTenDataFiles(folder)).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(2, agent.Calls.Count);
        Assert.True(scratchKept, "a file the round wrote before the check is not the runner's to remove");
        Assert.Contains("scratch.js", agent.Sessions[0].Messages[1].Text, StringComparison.Ordinal);
        Assert.Single(after.Events!, runEvent => runEvent.Kind == UnlistedKind);
        Assert.False(Directory.Exists(Path.Combine(repo, "data")));
    }

    [Fact]
    public async Task A_folder_that_is_not_a_git_repository_keeps_today_s_extra_round_and_removes_nothing()
    {
        string folder = Path.Combine(PlansDirectory, "plain");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "a.txt"), "old a");
        PlanRecord plan = OnePlan(folder, "a.txt");
        int round = 0;
        bool filesKept = false;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            round++;
            File.WriteAllText(Path.Combine(folder, "a.txt"), $"new {round}");
            if (round == 2)
            {
                filesKept = Directory.Exists(Path.Combine(folder, "data"));
                Directory.Delete(Path.Combine(folder, "data"), recursive: true);
            }

            return Task.FromResult("Changed a.");
        });

        await Runner(agent, (_, directory) => WriteTenDataFiles(directory)).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(2, agent.Calls.Count);
        Assert.True(filesKept, "without a listing from git the files are left for the worker to delete");
        Assert.Single(after.Events!, runEvent => runEvent.Kind == UnlistedKind);
        Assert.DoesNotContain(after.Events!, runEvent => runEvent.Kind == RunEventKind.LeftoversRemoved);
        // A folder that is not a git repository has no listing by nature, so the skip is not written to the run log.
        Assert.DoesNotContain(after.Events!, runEvent => runEvent.Kind == RunEventKind.LeftoversSkipped);
    }

    [Fact]
    public async Task The_plan_tools_removal_takes_only_what_the_run_created_and_reports_nothing_outside_a_repository()
    {
        string repo = Repository();
        Directory.CreateDirectory(Path.Combine(repo, "data"));
        File.WriteAllText(Path.Combine(repo, "data", "kept.json"), "{}");
        var tools = new PlanTools(Store, Valid, (command, directory, _) => Task.FromResult(
            command.StartsWith("git ", StringComparison.Ordinal) ? RunGit(command, directory) : Pass));
        IReadOnlyList<string>? before = await tools.Git.UntrackedFilesAsync(repo, default);
        Assert.NotNull(before);
        Assert.Contains("data/kept.json", before, StringComparer.Ordinal);

        File.WriteAllText(Path.Combine(repo, "data", "new.json"), "{}");
        LeftoverRemoval removal = await tools.Leftovers.RemoveTestRunLeftoversAsync(repo, before, [], default);

        Assert.Equal(["data/new.json"], removal.Removed);
        Assert.Null(removal.Skipped);
        Assert.True(File.Exists(Path.Combine(repo, "data", "kept.json")));

        string plain = Path.Combine(PlansDirectory, "plain-seam");
        Directory.CreateDirectory(plain);
        LeftoverRemoval unavailable = await tools.Leftovers.RemoveTestRunLeftoversAsync(plain, [], [], default);
        Assert.Empty(unavailable.Removed);
        Assert.NotNull(unavailable.Skipped);
    }

    [Fact]
    public async Task A_file_git_tracks_is_never_removed_even_when_the_untracked_listing_names_it()
    {
        string repo = Path.Combine(PlansDirectory, "repo-tracked");
        Directory.CreateDirectory(Path.Combine(repo, "src"));
        File.WriteAllText(Path.Combine(repo, "src", "index.ts"), "tracked");
        File.WriteAllText(Path.Combine(repo, "made.json"), "{}");
        var tools = new PlanTools(Store, Valid, (command, _, _) =>
        {
            bool zero = command.Contains(" -z", StringComparison.Ordinal);
            string output = command.Contains("--others", StringComparison.Ordinal) ? "src/index.ts\0made.json\0" : "src/index.ts\0";
            return Task.FromResult($"Exit code: 0\n--- stdout ---\n{(zero ? output : output.Replace('\0', '\n'))}--- stderr ---\n");
        });

        LeftoverRemoval result = await tools.Leftovers.RemoveTestRunLeftoversAsync(repo, [], [], default);

        Assert.True(File.Exists(Path.Combine(repo, "src", "index.ts")));
        Assert.Equal(["made.json"], result.Removed);
    }

    [Fact]
    public async Task A_listing_with_a_backslash_name_never_removes_the_tracked_file_the_name_looks_like()
    {
        string repo = Path.Combine(PlansDirectory, "repo-backslash");
        Directory.CreateDirectory(Path.Combine(repo, "src"));
        File.WriteAllText(Path.Combine(repo, "src", "index.ts"), "tracked");
        File.WriteAllText(Path.Combine(repo, "made.json"), "{}");
        // The quoted, escaped listing git gives without -z, and the NUL separated one.
        string quoted = "\"src\\\\index.ts\"\n\"made.json\"\n";
        string nulSeparated = "src\\index.ts\0made.json\0";
        var tools = new PlanTools(Store, Valid, (command, _, _) =>
        {
            bool zero = command.Contains(" -z", StringComparison.Ordinal);
            string output = command.Contains("--others", StringComparison.Ordinal)
                ? (zero ? nulSeparated : quoted)
                : (zero ? "src/index.ts\0" : "src/index.ts\n");
            return Task.FromResult($"Exit code: 0\n--- stdout ---\n{output}--- stderr ---\n");
        });

        LeftoverRemoval result = await tools.Leftovers.RemoveTestRunLeftoversAsync(repo, [], [], default);

        Assert.True(File.Exists(Path.Combine(repo, "src", "index.ts")), "the tracked file stays");
        Assert.Equal(["made.json"], result.Removed);
        Assert.False(File.Exists(Path.Combine(repo, "made.json")));
    }
}
