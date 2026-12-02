using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

internal sealed class FakeValidator(Func<string, DiagramCheck> check) : IDiagramValidator
{
    public Task<DiagramCheck> CheckAsync(string code, CancellationToken cancellationToken) => Task.FromResult(check(code));
}

public abstract class PlanTestBase : IDisposable
{
    private readonly string _dir = ScratchPaths.Unique("fleet-plan-tests-");

    protected PlanTestBase()
    {
        Directory.CreateDirectory(_dir);
        Store = TestPlanStores.Open(_dir);
    }

    internal FleetPlanStore Store { get; }

    protected string PlansDirectory => _dir;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    internal static PlanStepInput Step(string title, string? verify = "dotnet build", string? tier = null) =>
        new(title, "detail of " + title, ["a.cs"], verify, tier);

    // The runner core for a test that builds one of its parts directly. Those parts never call the tools or the agent given here.
    internal PlanRunnerCore CoreFor() =>
        new(Store, new PlanTools(Store, TestDoubles.Valid, (command, _, _) => Task.FromResult(TestDoubles.Pass(command))),
            new FakeStepAgent((_, _, _) => Task.FromResult("unused")), NullLogger.Instance, new PlanRunnerOptions(), new PlanRunnerServices(),
            new PlanRunnerClock());

    internal PlanRecord NewPlan(params PlanStepInput[] steps) =>
        Store.Create(new PlanDraft("Add a rate limiter", "Limit requests", @"C:\work", ["a"], ["q?"], ["r"], null, null, steps.Length > 0 ? steps : [Step("one")]));
}
