using Microsoft.Extensions.Logging.Abstractions;
using static AgentFleet.Tests.TestDoubles;

namespace AgentFleet.Tests;

public sealed partial class PlanContextTests : ContextTestBase
{
    private FleetPlanStore Plans { get; set; }

    private readonly string _project;

    public PlanContextTests()
    {
        Plans = new FleetPlanStore(Configuration);
        _project = Path.Combine(Root, "project");
        Directory.CreateDirectory(_project);
    }

    private string File1 => Path.Combine(_project, "a.txt");

    private PlanRunner Runner(FakeStepAgent agent, FleetPlanStore? plans = null, TimeSpan? timeout = null, bool gitSeesFiles = false)
    {
        plans ??= Plans;
        // By default git sees nothing here. With gitSeesFiles it is git as the runner sees it over the real project folder:
        // every file in it is "changed or new", so a file the model writes shows up in the runner's before and after snapshots
        // (see PlanRepairTests.RepairTools).
        var tools = new PlanTools(plans, Valid, (command, _, _) => Task.FromResult(command switch
        {
            _ when !gitSeesFiles => "Exit code: 0\n--- stdout ---\nok",
            "git rev-parse --show-toplevel" => $"Exit code: 0\n--- stdout ---\n{_project}",
            "git rev-parse HEAD" => "Exit code: 0\n--- stdout ---\nabc123",
            _ when command.Contains("--untracked-files=all", StringComparison.Ordinal) =>
                "Exit code: 0\n--- stdout ---\n" + string.Join("\n",
                    Directory.GetFiles(_project, "*", SearchOption.AllDirectories)
                        .Select(file => "?? " + Path.GetRelativePath(_project, file).Replace('\\', '/'))),
            _ => "Exit code: 0\n--- stdout ---\nok"
        }), Journal);
        return new PlanRunnerBuilder(plans).WithAgent(agent).WithTools(tools).WithAttemptTimeout(timeout)
            .WithRecorder(new PlanContextRecorder(Store, plans, NullLogger.Instance)).WithJournal(Journal).Build();
    }

    private PlanRunner RecordingRunner(FakeStepAgent agent, PlanTools tools) =>
        new PlanRunnerBuilder(Plans).WithAgent(agent).WithTools(tools)
            .WithRecorder(new PlanContextRecorder(Store, Plans, NullLogger.Instance)).WithJournal(Journal).Build();

    private PlanRecord Approved(FleetPlanStore plans, params PlanStepInput[] steps)
    {
        PlanRecord plan = plans.Create(new PlanDraft("Rate limiting", "Limit login attempts", _project, ["requests are keyed by address"], [], ["shared NAT"], null, null, steps));
        return plans.Approve(plan.Id, autoRetries: 0)!;
    }

    private static PlanStepInput Step(string title, string file, string? tier = "standard", bool retrySafe = false) =>
        new(title, "detail of " + title, [file], "check", tier, RetrySafe: retrySafe);
}
