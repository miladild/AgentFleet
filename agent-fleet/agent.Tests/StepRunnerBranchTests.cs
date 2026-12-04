using Microsoft.Extensions.Configuration;
using static AgentFleet.Tests.TestDoubles;

namespace AgentFleet.Tests;

/// <summary>
/// Characterization of step-loop branches that the other step tests do not reach: a reviewer's rejection that is not yet
/// the end of the step, a round that passes after the step's working time has run out, and a check that reports a missing
/// SDK on a round the model wrote (not a recovered worker).
/// </summary>
public sealed class StepRunnerBranchTests : PlanTestBase
{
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

    // Git as the runner sees it, over the real project folder: every file in it is "changed or new", and the check is the given function.
    private PlanTools RepairTools(Func<string, string> verify)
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

    private PlanRunner RunnerFor(FakeStepAgent agent, Func<string, string> verify, TimeSpan? stepClock = null, Func<DateTimeOffset>? utcNow = null,
        FleetOptions? fleet = null) =>
        new PlanRunnerBuilder(Store).WithAgent(agent).WithTools(RepairTools(verify)).WithFleetOptions(fleet)
            .WithRoundsPerRung(RepairLadder.DefaultRoundsPerRung).WithStepClock(stepClock).WithoutDelays().WithUtcNow(utcNow).Build();

    private PlanRecord PlanWith(params PlanStepInput[] steps) =>
        Store.Approve(Store.Create(TestPlans.Draft("Step branches", "goal", ProjectDirectory, steps, PlanRecoveryScope.WorkerOnly)).Id)!;

    // Two worker machines and no hub: the step's author is worker-a, so the reviewer the runner picks is worker-b.
    private FleetOptions TwoWorkers()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["FLEET_CONFIG_PATH"] = Path.Combine(PlansDirectory, "fleet.config.json")
            })
            .Build();
        var configStore = new FleetConfigStore(configuration);
        configStore.Save(configStore.Current with { Nodes = [WorkerNode("worker-a"), WorkerNode("worker-b")] });
        return FleetOptions.Load(configuration, configStore);
    }

    private static FleetNodeConfig WorkerNode(string name) => new(name, $"http://{name}.example.test/v1", "m", "worker", "standard");

    [Fact]
    public async Task A_step_whose_check_passes_but_whose_reviewer_rejects_it_is_not_done_until_a_later_round_passes_review()
    {
        File.WriteAllText(Path.Combine(ProjectDirectory, "test.txt"), "initial");
        PlanRecord plan = Store.Create(TestPlans.Draft("Review rejects", "goal", ProjectDirectory,
            [new PlanStepInput("review me", "Write to test.txt", ["test.txt"], "check", "standard")], PlanRecoveryScope.WorkerOnly));
        Store.SelectMachine(plan.Id, 1, "worker-a", out _);
        Store.Approve(plan.Id, recoveryScope: PlanRecoveryScope.WorkerOnly, autoRetries: 0, review: PlanSecondOpinion.Auto);

        int writes = 0;
        int reviews = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            File.WriteAllText(Path.Combine(ProjectDirectory, "test.txt"), $"version {++writes}");
            return Task.FromResult("Worked on it.");
        })
        {
            // The first review rejects with a finding; the second accepts.
            Auditor = _ => ++reviews == 1
                ? new StepAgentReply("FAIL\n1. test.txt: the greeting is missing", 0, false)
                : new StepAgentReply("PASS\nThe greeting is there now.", 0, false)
        };

        await RunnerFor(agent, _ => Pass("check"), fleet: TwoWorkers()).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(2, agent.Calls.Count);

        // The rejection is logged before the step is marked done, and the step is marked done once, after the accepted round.
        List<PlanRunEvent> events = after.Events!.ToList();
        int rejection = events.FindIndex(runEvent => runEvent.Kind == RunEventKind.StepReview && runEvent.FailureClass == "Failed");
        int done = events.FindIndex(runEvent => runEvent.Kind == RunEventKind.StepDone);
        Assert.True(rejection >= 0, "the reviewer's rejection is in the run log");
        Assert.True(rejection < done, "the step was marked done only after the reviewer accepted a later round");
        Assert.Single(events, runEvent => runEvent.Kind == RunEventKind.StepDone);
        // A passing check is written as passed only when its round is accepted, so the rejected round writes no pass.
        Assert.Single(events, runEvent => runEvent.Kind == RunEventKind.CheckPassed);

        // The rejection reaches the step's own conversation as the next round's message, and the second round is the one that is accepted.
        FakeStepSession session = Assert.Single(agent.Sessions);
        Assert.Contains("the greeting is missing", session.Messages[1].Text, StringComparison.Ordinal);
        Assert.Contains("Not accepted: a reviewer", session.Messages[1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_round_that_passes_after_the_step_working_time_is_used_up_still_finishes_the_step()
    {
        PlanRecord plan = PlanWith(new PlanStepInput("fix the widget", "detail", ["a.cs"], "check", "standard"));
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            // The only round takes eleven minutes on a step that has ten minutes of working time.
            now += TimeSpan.FromMinutes(11);
            File.WriteAllText(SourceFile, "fixed");
            return Task.FromResult("Fixed it.");
        });

        await RunnerFor(agent, Pass, stepClock: TimeSpan.FromMinutes(10), utcNow: () => now).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Single(agent.Calls);
        Assert.Equal(StepStatus.Done, after.Steps[0].Status);
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.DoesNotContain(after.Events!, runEvent => runEvent.Kind == RunEventKind.StepTimeLimit);
    }

    [Fact]
    public async Task A_model_round_whose_check_reports_a_missing_SDK_parks_the_step_as_an_environment_issue_after_one_call()
    {
        PlanRecord plan = PlanWith(new PlanStepInput("fix the widget", "detail", ["a.cs"], "check", "standard"));
        var agent = new FakeStepAgent((_, _, _) =>
        {
            File.WriteAllText(SourceFile, "anything");
            return Task.FromResult("Wrote the file.");
        });

        await RunnerFor(agent, command => command == "check"
                ? "Exit code: 1\n--- stdout ---\nNo compatible .NET SDK was found."
                : Pass(command))
            .RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Single(agent.Calls);
        Assert.Equal(StepStatus.Parked, after.Steps[0].Status);
        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.DoesNotContain(after.Events!, runEvent => runEvent.Kind == RunEventKind.StepDone);
        PlanRunEvent parked = Assert.Single(after.Events!, runEvent => runEvent.Kind == RunEventKind.StepParked);
        Assert.Contains("Environment issue:", parked.Detail, StringComparison.Ordinal);
        Assert.Contains("No compatible .NET SDK was found.", parked.Detail, StringComparison.Ordinal);
        Assert.Contains("Automatic retries stopped", parked.Detail, StringComparison.Ordinal);
    }
}
