using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

// A plan does not start while another long job uses the machines plans need (training holds the hub's GPU, an Ollama update
// restarts Ollama). Every way of starting a plan is refused with the reason, and nothing about the plan changes.
public sealed class PlanStartRefusalTests : PlanTestBase, IDisposable
{
    // The host's config and context record live apart from the plans. The context store keeps its database open through the
    // connection pool, so the folder's teardown closes those connections first.
    private readonly ScratchFolder _host = new("fleet-plan-start-", ScratchTeardown.ReleaseDatabases);

    public new void Dispose()
    {
        try
        {
            _host.Dispose();
        }
        finally
        {
            base.Dispose();
        }
    }

    private const string Reason = "A model lab training job is running and uses a machine plans need. Wait until it has finished before starting a plan.";

    private PlanRecord Blocked() =>
        Store.Update(NewPlan(Step("one"), Step("two")).Id, current => current with
        {
            Status = PlanStatus.Blocked,
            Steps = [current.Steps[0] with { Status = StepStatus.Parked }, current.Steps[1]]
        })!;

    private async Task<WebApplication> StartAsync()
    {
        string root = _host;
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["FLEET_CONFIG_PATH"] = Path.Combine(root, "fleet.config.json"),
            ["FLEET_CONTEXTS_DIR"] = Path.Combine(root, "contexts"),
            ["FLEET_SESSIONS_DIR"] = Path.Combine(root, "sessions")
        }).Build();
        var contextStore = new FleetContextStore(configuration);
        var tools = new PlanTools(Store, TestDoubles.Valid, (command, _, _) => Task.FromResult(TestDoubles.Pass(command)));
        PlanRunner runner = new PlanRunnerBuilder(Store).WithAgent(new FakeStepAgent((_, _, _) => Task.FromResult("unused"))).Build();
        var configStore = new FleetConfigStore(configuration);

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        WebApplication app = builder.Build();
        PlanEndpoints.Map(app, new PlanEndpointServices(Store, runner, FleetOptions.Load(configuration, configStore),
            new PlanSubmitServices(Store, tools.Proposer, configStore, contextStore,
                new FleetContextJournal(contextStore, new FleetRequestContext(), NullLogger.Instance))));
        await app.StartAsync();
        return app;
    }

    private static async Task<string> ErrorOf(HttpResponseMessage response)
    {
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("error").GetString()!;
    }

    [Fact]
    public void Approving_while_a_long_job_refuses_throws_with_the_reason_and_changes_nothing()
    {
        PlanRecord plan = NewPlan();
        int approvedEvents = 0;
        Store.Approved += _ => approvedEvents++;
        Store.StartRefusal = () => Reason;

        PlanStartRefusedException refused = Assert.Throws<PlanStartRefusedException>(() => Store.Approve(plan.Id));

        Assert.Equal(Reason, refused.Message);
        Assert.Equal(PlanStatus.AwaitingApproval, Store.Get(plan.Id)!.Status);
        Assert.Equal(0, approvedEvents);
    }

    [Fact]
    public async Task The_approve_route_answers_409_with_the_reason_and_the_plan_keeps_waiting()
    {
        PlanRecord plan = NewPlan();
        Store.StartRefusal = () => Reason;
        await using WebApplication app = await StartAsync();

        HttpResponseMessage response = await app.GetTestClient().PostAsync($"/api/plans/{plan.Id}/approve", null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(Reason, await ErrorOf(response));
        Assert.Equal(PlanStatus.AwaitingApproval, Store.Get(plan.Id)!.Status);
    }

    [Theory]
    [InlineData("retry?step=1")]
    [InlineData("skip?step=1&resume=true")]
    public async Task Retrying_or_skipping_into_a_resumed_plan_answers_409_before_the_step_is_touched(string route)
    {
        PlanRecord plan = Blocked();
        Store.StartRefusal = () => Reason;
        await using WebApplication app = await StartAsync();

        HttpResponseMessage response = await app.GetTestClient().PostAsync($"/api/plans/{plan.Id}/{route}", null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(Reason, await ErrorOf(response));
        PlanRecord stored = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Blocked, stored.Status);
        Assert.Equal(StepStatus.Parked, stored.Steps[0].Status);
    }

    [Fact]
    public async Task Skipping_without_resume_still_works_while_a_long_job_runs()
    {
        PlanRecord plan = Blocked();
        Store.StartRefusal = () => Reason;
        await using WebApplication app = await StartAsync();

        HttpResponseMessage response = await app.GetTestClient().PostAsync($"/api/plans/{plan.Id}/skip?step=1", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(PlanStatus.Blocked, Store.Get(plan.Id)!.Status);
    }

    [Fact]
    public async Task A_plan_submitted_to_start_at_once_is_refused_and_not_saved()
    {
        Store.StartRefusal = () => Reason;
        await using WebApplication app = await StartAsync();
        string body = """{"title":"Add a rate limiter","workingDirectory":"C:\\work","approve":true,"steps":[{"title":"one","detail":"d","files":["a.cs"],"verify":"dotnet build"}]}""";

        HttpResponseMessage response = await app.GetTestClient().PostAsync("/api/plans", new StringContent(body, Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(Reason, await ErrorOf(response));
        Assert.Empty(Store.List());
    }

    [Fact]
    public void The_approval_word_in_chat_leaves_the_plan_waiting_and_tells_the_model_why()
    {
        PlanRecord plan = NewPlan();
        Store.StartRefusal = () => Reason;

        PlanGateResult gate = PlanGate.Evaluate(true,
            [new ChatMessage(ChatRole.Tool, [new FunctionResultContent("call", $"Plan saved. [plan:{plan.Id}]")]), new ChatMessage(ChatRole.User, "approve")], Store);
        (IReadOnlyList<ChatMessage> messages, _) = FleetPlanModeInjection.ApplyPlanMode(
            [new ChatMessage(ChatRole.User, "approve")], null, gate,
            new PlanModeEnvironment(new HashSet<string>(), TestFirstMode.Off, []));

        Assert.Equal(PlanPhase.Planning, gate.Phase);
        Assert.Equal(Reason, gate.ApprovalRefused);
        Assert.Equal(PlanStatus.AwaitingApproval, Store.Get(plan.Id)!.Status);
        Assert.Contains(Reason, messages[0].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_a_refusal_a_plan_is_approved_as_before()
    {
        PlanRecord plan = NewPlan();
        Store.StartRefusal = () => null;

        Assert.Equal(PlanStatus.Approved, Store.Approve(plan.Id)!.Status);
    }
}
