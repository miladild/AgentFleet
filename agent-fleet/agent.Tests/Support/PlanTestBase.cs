using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

/// <summary>A diagram validator whose verdict on each diagram comes from the function the test gives.</summary>
internal sealed class FakeValidator(Func<string, DiagramCheck> check) : IDiagramValidator
{
    /// <summary>A validator that says every diagram is valid and checked, and hands the code back unchanged.</summary>
    public static readonly FakeValidator AlwaysValid = new(code => new DiagramCheck(true, true, code, null));

    /// <inheritdoc />
    public Task<DiagramCheck> CheckAsync(string code, CancellationToken cancellationToken) => Task.FromResult(check(code));
}

public abstract class PlanTestBase : IDisposable
{
    private readonly ScratchFolder _dir = new("fleet-plan-tests-");

    protected PlanTestBase()
    {
        Store = TestPlanStores.Open(_dir);
    }

    internal FleetPlanStore Store { get; }

    protected string PlansDirectory => _dir;

    public void Dispose() => _dir.Dispose();

    internal static PlanStepInput Step(string title, string? verify = "dotnet build", string? tier = null) =>
        new(title, "detail of " + title, ["a.cs"], verify, tier);

    // The runner core for a test that builds one of its parts directly. Those parts never call the tools or the agent given here.
    internal PlanRunnerCore CoreFor() =>
        new(Store, new PlanTools(Store, TestDoubles.Valid, (command, _, _) => Task.FromResult(TestDoubles.Pass(command))),
            new FakeStepAgent((_, _, _) => Task.FromResult("unused")), NullLogger.Instance, new PlanRunnerOptions(), new PlanRunnerServices(),
            new PlanRunnerClock());

    internal PlanRecord NewPlan(params PlanStepInput[] steps) =>
        Store.Create(TestPlans.Draft("Add a rate limiter", "Limit requests", @"C:\work", steps.Length > 0 ? steps : [Step("one")]));
}
