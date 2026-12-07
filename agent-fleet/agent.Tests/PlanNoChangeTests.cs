using Microsoft.Extensions.Logging.Abstractions;
using static AgentFleet.Tests.TestDoubles;

namespace AgentFleet.Tests;

/// <summary>
/// When a step names files to change and a round passes but changed nothing, the pass is not accepted
/// and the repair ladder gives the step more rounds. The rule has exemptions: steps that name no files,
/// the last step of a longer plan, and steps that had an earlier round with an edit tool call.
/// The tests live in one class per area (PlanNoChangeTests*) so the areas run in parallel; this base holds what they share.
/// </summary>
public abstract partial class PlanNoChangeTestBase : PlanTestBase
{
    internal string ProjectDirectory
    {
        get
        {
            string directory = Path.Combine(PlansDirectory, "project");
            Directory.CreateDirectory(directory);
            return directory;
        }
    }

    internal PlanTools RepairTools(Func<string, string> verify)
    {
        string project = ProjectDirectory;
        return new PlanTools(Store, Valid, (command, _, _) => Task.FromResult(command switch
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
    }

    internal PlanRunner RepairRunner(FakeStepAgent agent, Func<string, string> verify,
        int roundsPerRung = RepairLadder.DefaultRoundsPerRung, HarnessOptions? harness = null) =>
        new PlanRunnerBuilder(Store).WithAgent(agent).WithTools(RepairTools(verify)).WithRoundsPerRung(roundsPerRung)
            .WithoutDelays().WithHarness(harness).Build();

    // A project git cannot read: every git command fails, so the runner cannot tell which files a round changed.
    internal PlanRunner NoGitRunner(FakeStepAgent agent, Func<string, string> verify) =>
        new PlanRunnerBuilder(Store).WithAgent(agent)
            .WithTools(new PlanTools(Store, Valid, (command, _, _) => Task.FromResult(
                command.StartsWith("git ", StringComparison.Ordinal) ? "Exit code: 128\n--- stdout ---\n" : verify(command))))
            .WithoutDelays().Build();

    internal PlanRecord OneStepPlan(params PlanStepInput[] steps) =>
        Store.Approve(Store.Create(TestPlans.Draft("Plan", "goal", ProjectDirectory, steps)).Id)!;

    internal static PlanStepInput StepNoFiles(string title, string? verify = "check") =>
        new(title, "detail", [], verify, "standard");
}
