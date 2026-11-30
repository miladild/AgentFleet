using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

/// <summary>
/// A stuck-step streak belongs to one attempt of one run. When a run ends early, the streak it left must not count toward the next
/// run of the same plan: a re-approved step starts its attempts again from 1, so the next run's first attempt has the same key as
/// the old one, and its first time limit would be counted as a repeat.
/// </summary>
public sealed class PlanRunnerStuckStreakTests : PlanTestBase
{
    private static readonly FakeValidator Valid = new(code => new DiagramCheck(true, true, code, null));

    private string ProjectDirectory
    {
        get
        {
            string directory = Path.Combine(PlansDirectory, "project");
            Directory.CreateDirectory(directory);
            return directory;
        }
    }

    private string SourceFile => Path.Combine(ProjectDirectory, "a.cs");

    private static string Pass(string _) => "Exit code: 0\n--- stdout ---\nok";

    // The runner's time limit; the printed part differs from run to run, as a real run's does.
    private static string KilledAfter(string printed) =>
        $"Error: command exceeded the 120s timeout and was killed.\n--- partial stdout ---\nok {printed}\n--- partial stderr ---\n";

    private PlanRunner Runner(FakeStepAgent agent, Func<string, string> verify, Func<DateTimeOffset> clock)
    {
        string project = ProjectDirectory;
        var tools = new PlanTools(Store, Valid, (command, _, _) => Task.FromResult(command switch
        {
            "git rev-parse --show-toplevel" => $"Exit code: 0\n--- stdout ---\n{project}",
            "git rev-parse HEAD" => "Exit code: 0\n--- stdout ---\nabc123",
            _ when command.Contains("--untracked-files=all", StringComparison.Ordinal) =>
                "Exit code: 0\n--- stdout ---\n" + string.Join("\n",
                    Directory.GetFiles(project, "*", SearchOption.AllDirectories)
                        .Select(file => "?? " + Path.GetRelativePath(project, file).Replace('\\', '/'))),
            _ when command.StartsWith("git ", StringComparison.Ordinal) => "Exit code: 0\n--- stdout ---\n",
            _ => verify(command)
        }));
        return new PlanRunner(Store, tools, agent, NullLogger.Instance, roundsPerRung: RepairLadder.DefaultRoundsPerRung,
            transientDelay: _ => TimeSpan.Zero, delayAsync: (_, _) => Task.CompletedTask, utcNow: clock);
    }

    private PlanRecord OneStepPlan() =>
        Store.Approve(Store.Create("Plan", "goal", ProjectDirectory, ["a"], ["q?"], ["r"], null, null,
            [new PlanStepInput("edit a", "detail", ["a.cs"], "check1", "standard")]).Id)!;

    // A model that writes a different a.cs each round, so no round changes nothing.
    private FakeStepAgent Writing()
    {
        int rounds = 0;
        return new FakeStepAgent((_, _, _) =>
        {
            File.WriteAllText(SourceFile, "round " + ++rounds);
            return Task.FromResult("Done.");
        });
    }

    [Fact]
    public async Task A_streak_left_by_a_run_that_hit_its_deadline_does_not_count_toward_the_next_run_of_the_same_plan()
    {
        PlanRecord plan = OneStepPlan();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        int checks = 0;
        FakeStepAgent agent = Writing();
        PlanRunner runner = Runner(agent, command =>
        {
            if (command != "check1")
            {
                return Pass(command);
            }

            checks++;
            if (checks == 1)
            {
                // The first check hits the time limit, then the clock passes the run deadline before the next round starts.
                now = Store.Get(plan.Id)!.RunDeadlineUtc!.Value.AddMinutes(1);
                return KilledAfter("a");
            }

            return checks == 2 ? KilledAfter("b") : Pass(command);
        }, () => now);

        await runner.RunPlanAsync(plan.Id, default);
        Assert.Equal(PlanStatus.Blocked, Store.Get(plan.Id)!.Status);

        // Re-approve the same plan and run it again in the same runner. Its first time limit is its first in a row.
        now = DateTimeOffset.UtcNow;
        Store.Approve(plan.Id);
        await runner.RunPlanAsync(plan.Id, default);

        List<FakeStepCall> messages = agent.Sessions.SelectMany(session => session.Messages).ToList();
        Assert.Contains(messages, message => message.Text.Contains("--- partial stdout ---\nok b", StringComparison.Ordinal));
        Assert.DoesNotContain(messages, message => message.Text.Contains("times in a row", StringComparison.Ordinal));
    }
}
