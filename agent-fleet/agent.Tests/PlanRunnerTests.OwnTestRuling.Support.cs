namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTests
{
// Runner-level tests of a ruling on a test the step wrote itself: measured, a worker wrote a wrong test and then changed correct
// code to satisfy it for fifteen rounds. After rounds in a row failing only on such tests, an independent model rules on it.

    private static PlanStepInput StepWithItsOwnTest() =>
        new("Implement limits", "Reject zero, with a test for it", ["src/limit.cs", LimitTestFile], "dotnet test", "standard");

    private PlanRunner OwnTestRunner(IStepAgent agent, FakeWorkerWorkspaceManager workspaces, FleetOptions options, FleetHealthMonitor health,
        Func<string, string> run, HarnessOptions? harness = null, int roundsPerRung = 2) =>
        new PlanRunnerBuilder(Store).WithAgent(agent)
            .WithTools(new PlanTools(Store, Valid, (command, directory, token) => command.StartsWith("git ", StringComparison.Ordinal)
                ? FailFirstTests.RunShell(command, directory, token) : Task.FromResult(run(command))))
            .WithFleetOptions(options).WithHealthMonitor(health).WithWorkers(workspaces).WithoutDelays()
            .WithRoundsPerRung(roundsPerRung).WithFailFirst(FailFirstMode.Off).WithTestFirst(TestFirstMode.Off).WithHarness(harness).Build();

    // The step's model writes its test in the first message and changes the code in every message after it.
    private static FakeStepAgent WritesItsOwnTest(string project, RulingBudget budget, string testFile = WrongTest)
    {
        int calls = 0;
        return new FakeStepAgent((_, _, _) =>
        {
            if (calls++ == 0) WriteProjectFile(project, LimitTestFile, testFile);
            WriteProjectFile(project, "src/limit.cs", $"version {calls}\n");
            return Task.FromResult("The code is right; the provider in my test always returns the same price.");
        })
        {
            Auditor = call => call.Role == PlanRunnerToolPolicy.TestRulingRole
                ? budget.Answer(call)
                : new StepAgentReply("The check is sound.", 0, false)
        };
    }

    private static FakeWorkerWorkspaceManager CleanWorkspaces() =>
        new(new WorkerWorkspaceRecoveryAnalysis([], [], []));

    private static async Task RunThenDeleteTreeAsync(string project, Func<Task> body)
    {
        try
        {
            await body();
        }
        finally
        {
            ScratchPaths.DeleteTree(project);
        }
    }
}
