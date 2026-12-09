using static AgentFleet.Tests.TestDoubles;

namespace AgentFleet.Tests;

/// <summary>
/// In test-first mode a skeleton step whose build passes but whose code holds no body that throws "not implemented" gets one more
/// round in the same conversation, not charged to the rung, once per attempt. After that round the step is accepted even if the
/// bodies still do the work, and the step-done note names the files: the rule never climbs the ladder or parks the step.
/// </summary>
public sealed class PlanRunnerSkeletonBodiesTests : PlanNoChangeTestBase
{
    private const string SkeletonKind = "skeleton-bodies";
    private const string SkeletonAcceptedKind = "skeleton-bodies-accepted";
    private const string SkeletonDetail = "Create a skeleton of src/limits.ts whose bodies throw \"not implemented\"";
    private const string RealBody = "export function limit(n: number): number {\n  if (n <= 0) throw new RangeError(\"zero\");\n  return n;\n}\n";
    private const string StubBody = "export function limit(n: number): number {\n  throw new Error(\"not implemented\");\n}\n";

    // What one run did: the plan afterwards, the fake model, and how many rounds the skeleton step took.
    private sealed record SkeletonRun(PlanRecord Plan, FakeStepAgent Agent, int SkeletonRounds);

    private int Count(string planId, string kind) => Store.Get(planId)?.Events?.Count(runEvent => runEvent.Kind == kind) ?? 0;

    // A three-step plan: the skeleton step, the tests step (or an ordinary step when testsStepFollows is false), and the step
    // that writes the behaviour. The tests fail until the last step has run, as the tests step requires.
    private async Task<SkeletonRun> RunAsync(Func<int, string> skeletonBody, bool testFirst = true, string skeletonDetail = SkeletonDetail,
        bool testsStepFollows = true)
    {
        WriteProjectFile("src/limits.ts", "export {};\n");
        PlanStepInput second = testsStepFollows
            ? new PlanStepInput("Write limits tests", "Reject zero", ["tests/limits.test.ts"], "tests-cmd", "standard", Kind: "tests")
            : Listed("Add the other module", "check", "src/other.ts");
        PlanRecord plan = Store.Approve(Store.Create(TestPlans.Draft("Skeleton plan", "goal", ProjectDirectory,
            [
                Listed("Add the limits skeleton", "npx tsc --noEmit", "src/limits.ts") with { Detail = skeletonDetail },
                second,
                Listed("Implement limits", FinalCheckCommand, "src/limits.ts")
            ])).Id)!;
        int current = 0;
        int skeletonRounds = 0;
        bool implemented = false;
        var agent = new FakeStepAgent((prompt, _, _) =>
        {
            for (int number = 1; number <= 3; number++)
            {
                if (prompt.Contains($"This step ({number} of 3)", StringComparison.Ordinal))
                {
                    current = number;
                }
            }

            switch (current)
            {
                case 1:
                    WriteProjectFile("src/limits.ts", skeletonBody(++skeletonRounds));
                    break;
                case 2 when testsStepFollows:
                    WriteProjectFile("tests/limits.test.ts", "test('rejects zero', () => expect(() => limit(0)).toThrow());\n");
                    break;
                case 2:
                    WriteProjectFile("src/other.ts", "export const other = 1;\n");
                    break;
                default:
                    implemented = true;
                    WriteProjectFile("src/limits.ts", "// limits\n" + RealBody);
                    break;
            }

            return Task.FromResult("Done.");
        });
        var runner = new PlanRunnerBuilder(Store).WithAgent(new TestWriterAgent(agent))
            .WithTools(RepairTools(command => command == "tests-cmd" && testFirst && !implemented ? TestsFailing : Pass(command)))
            .WithRoundsPerRung(1).WithFailFirst(FailFirstMode.Off).WithoutDelays()
            .WithTestFirst(testFirst ? TestFirstMode.On : TestFirstMode.Off).Build();

        await runner.RunPlanAsync(plan.Id, default);
        return new SkeletonRun(Store.Get(plan.Id)!, agent, skeletonRounds);
    }

    [Fact]
    public async Task A_skeleton_whose_bodies_do_the_work_gets_one_uncharged_round_and_is_done_once_they_throw()
    {
        SkeletonRun run = await RunAsync(round => round == 1 ? RealBody : StubBody);

        Assert.Equal(PlanStatus.Done, run.Plan.Status);
        Assert.Equal(2, run.SkeletonRounds);
        Assert.Equal(1, Count(run.Plan.Id, SkeletonKind));
        Assert.Equal(0, Count(run.Plan.Id, SkeletonAcceptedKind));
        // One round per rung: a charged send-back would have climbed and opened a new conversation, so both rounds share one.
        Assert.Equal(2, run.Agent.Sessions[0].Messages.Count);
        string extra = run.Agent.Sessions[0].Messages[1].Text;
        Assert.Contains("This is a skeleton step: its bodies must only throw \"not implemented\"", extra, StringComparison.Ordinal);
        Assert.Contains("None of src/limits.ts throws \"not implemented\"", extra, StringComparison.Ordinal);
        Assert.Contains(run.Plan.Events!, e => e.Kind == SkeletonKind && e.StepId == 1 &&
            e.Detail.Contains("no body of this skeleton step throws \"not implemented\": src/limits.ts", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_skeleton_the_worker_keeps_implemented_is_accepted_after_the_extra_round_with_a_note()
    {
        SkeletonRun run = await RunAsync(round => round == 1 ? RealBody : "// still working\n" + RealBody);

        Assert.Equal(PlanStatus.Done, run.Plan.Status);
        Assert.Equal(StepStatus.Done, run.Plan.Steps[0].Status);
        Assert.Equal(2, run.SkeletonRounds);
        Assert.Equal(2, run.Agent.Sessions[0].Messages.Count);
        Assert.Equal(1, Count(run.Plan.Id, SkeletonKind));
        Assert.Equal(1, Count(run.Plan.Id, SkeletonAcceptedKind));
        Assert.Contains(run.Plan.Events!, e => e.Kind == RunEventKind.StepDone && e.StepId == 1 &&
            e.Detail.Contains("Skeleton bodies still do the work: src/limits.ts.", StringComparison.Ordinal));
    }

    public static TheoryData<string> Exempt => ["test-first off", "bodies throw", "not a skeleton", "no tests step after it"];

    [Theory]
    [MemberData(nameof(Exempt))]
    public async Task No_extra_round_is_given_when_the_rule_does_not_apply(string exemption)
    {
        SkeletonRun run = exemption switch
        {
            "test-first off" => await RunAsync(_ => RealBody, testFirst: false),
            "bodies throw" => await RunAsync(_ => StubBody),
            "not a skeleton" => await RunAsync(_ => RealBody, skeletonDetail: "Add the limit function"),
            _ => await RunAsync(_ => RealBody, testsStepFollows: false)
        };

        Assert.Equal(1, run.SkeletonRounds);
        Assert.Equal(0, Count(run.Plan.Id, SkeletonKind));
        Assert.Equal(0, Count(run.Plan.Id, SkeletonAcceptedKind));
    }
}
