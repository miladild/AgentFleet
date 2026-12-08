using System.Text.Json;

namespace AgentFleet.Tests;

public sealed partial class PlanToolsTests : PlanTestBase
{
    private static readonly IDiagramValidator AlwaysValid = TestDoubles.Valid;

    private PlanTools Tools(Func<string, string> run, IDiagramValidator? validator = null) =>
        new(Store, validator ?? AlwaysValid, (command, _, _) => Task.FromResult(run(command)));

    private static readonly Func<string, string> Pass = TestDoubles.Pass;

    private static string Fail(string _) => TestDoubles.FailCompile(_);

    private static JsonElement? Steps(params PlanStepInput[] steps) => JsonSerializer.SerializeToElement(steps);

    private static JsonElement? Items(params string[] items) => JsonSerializer.SerializeToElement(items);

    private PlanRecord Approved(params PlanStepInput[] steps)
    {
        PlanRecord plan = NewPlan(steps);
        return Store.Approve(plan.Id)!;
    }

    [Fact]
    public async Task Proposing_a_plan_saves_it_and_tells_the_model_to_stop()
    {
        PlanTools tools = Tools(Pass);

        string reply = await tools.Proposer.ProposePlanAsync("T", "G", @"C:\p", Items("a"), null, Items("r"), "flowchart TD\n A-->B", Steps(Step("x")), default);

        PlanRecord saved = Assert.Single(Store.List()) is { } s ? Store.Get(s.Id)! : null!;
        Assert.Contains($"[plan:{saved.Id}]", reply);
        Assert.Contains("Do not start the work", reply);
        Assert.Equal("flowchart TD\n A-->B", saved.Diagram);
        Assert.Equal(PlanStatus.AwaitingApproval, saved.Status);
    }

    [Fact]
    public async Task A_proposed_plan_offers_the_hub_the_steps_its_workers_cannot_fix_and_the_user_can_still_choose_worker_only_at_approval()
    {
        await Tools(Pass).Proposer.ProposePlanAsync("T", "G", @"C:\p", Items("a"), null, Items("r"), null, Steps(Step("x")), default);
        PlanRecord proposed = Store.Get(Assert.Single(Store.List()).Id)!;

        // The ladder follows the plan's scope, whatever the fleet mode: unattended runs escalate unless told not to.
        Assert.Equal(PlanRecoveryScope.AllowHubRescue, proposed.RecoveryScope);
        Assert.Equal(PlanRecoveryScope.AllowHubRescue, Store.Approve(proposed.Id)!.RecoveryScope);

        PlanRecord other = NewPlan();
        Assert.Equal(PlanRecoveryScope.WorkerOnly, Store.Approve(other.Id, recoveryScope: PlanRecoveryScope.WorkerOnly)!.RecoveryScope);
    }

    [Fact]
    public async Task A_plan_without_steps_is_refused()
    {
        string reply = await Tools(Pass).Proposer.ProposePlanAsync("T", "G", null, null, null, null, null, Steps(), default);

        Assert.StartsWith("Error", reply);
        Assert.Empty(Store.List());
    }

    [Fact]
    public async Task A_broken_diagram_is_bounced_once_then_dropped_so_the_plan_is_never_lost()
    {
        var broken = new FakeValidator(code => new DiagramCheck(false, true, code, "Parse error on line 2"));
        PlanTools tools = Tools(Pass, broken);

        string first = await tools.Proposer.ProposePlanAsync("Same title", "G", @"C:\p", null, null, null, "flowchart TD\n A(", Steps(Step("x")), default);
        Assert.Contains("NOT saved", first);
        Assert.Contains("Parse error on line 2", first);
        Assert.Empty(Store.List());

        string second = await tools.Proposer.ProposePlanAsync("Same title", "G", @"C:\p", null, null, null, "flowchart TD\n A(", Steps(Step("x")), default);
        Assert.Contains("Plan saved", second);
        PlanRecord saved = Store.Get(Store.List()[0].Id)!;
        Assert.Null(saved.Diagram);
        Assert.Contains("left out", saved.DiagramNote);
    }

    [Fact]
    public async Task An_unchecked_diagram_is_kept_with_a_note()
    {
        var unchecked_ = new FakeValidator(code => new DiagramCheck(true, false, code, null));

        await Tools(Pass, unchecked_).Proposer.ProposePlanAsync("T", "G", @"C:\p", null, null, null, "flowchart TD\n A-->B", Steps(Step("x")), default);

        PlanRecord saved = Store.Get(Store.List()[0].Id)!;
        Assert.NotNull(saved.Diagram);
        Assert.Contains("could not be checked", saved.DiagramNote);
    }

    [Fact]
    public void GetPlan_without_an_id_shows_the_active_plan()
    {
        PlanRecord plan = NewPlan();

        Assert.Contains($"[plan:{plan.Id}]", Tools(Pass).Proposer.GetPlan(null));
        Assert.Contains("no plan", Tools(Pass).Proposer.GetPlan("0000"), StringComparison.OrdinalIgnoreCase);
    }

    private static JsonElement Json(string json) => TestJson.Element(json);

    // Proposes a plan with the arguments the fleet's own model sent; only the steps differ between calls.
    private Task<string> ProposeWithModelArguments(JsonElement steps) => Tools(Pass).Proposer.ProposePlanAsync(
        "Create Token Bucket Rate Limiter Module",
        "Create a JavaScript module with a TokenBucket class and a test file",
        @"C:\work",
        Json("\"The directory exists and is writable. Node.js is installed on the system.\""),
        Json("\"None\""),
        Json("\"None significant\""),
        "",
        steps,
        default);

    // The arguments below are what the fleet's own model actually sent to propose_plan: text where
    // arrays were documented, and steps as plain strings. A strict schema rejected it (and the
    // framework hid why); accepting it produces a real plan.
    [Fact]
    public async Task The_arguments_a_real_model_sent_still_produce_a_plan()
    {
        string reply = await ProposeWithModelArguments(Json("[\"Create ratelimit.js with a TokenBucket class taking capacity and refillPerSecond, and a tryTake() method\",\"Create ratelimit.test.js using node:test\"]"));

        // Steps as bare strings are read (each one is named in the review), but they carry no checks, and a plan
        // without checks is sent back.
        Assert.Contains("NOT saved", reply);
        Assert.Contains("No step has a check", reply);
        Assert.Contains("Step 1 (Create ratelimit.js", reply);
        Assert.Contains("has no bounded check", reply);

        reply = await ProposeWithModelArguments(Json("[{\"title\":\"Create ratelimit.js with a TokenBucket class taking capacity and refillPerSecond, and a tryTake() method\",\"verify\":\"dotnet --version\"},{\"title\":\"Create ratelimit.test.js using node:test\",\"verify\":\"dotnet build\"}]"));

        // Every step carries a check and the last one checks the whole project.
        Assert.Contains("Plan saved", reply);
        PlanRecord plan = Store.Get(Store.List()[0].Id)!;
        Assert.Equal(2, plan.Steps.Count);
        Assert.StartsWith("Create ratelimit.js", plan.Steps[0].Title);
        Assert.Equal(["The directory exists and is writable. Node.js is installed on the system."], plan.Assumptions);
        Assert.Empty(plan.OpenQuestions);
        Assert.Empty(plan.Risks);
        Assert.Null(plan.Diagram);
    }

    [Fact]
    public async Task A_plan_with_no_usable_steps_tells_the_model_the_expected_shape()
    {
        string reply = await Tools(Pass).Proposer.ProposePlanAsync("T", "G", null, null, null, null, null, JsonDocument.Parse("[]").RootElement, default);

        Assert.StartsWith("Error", reply);
        Assert.Contains("title, detail, files, verify and tier", reply);
    }
}
