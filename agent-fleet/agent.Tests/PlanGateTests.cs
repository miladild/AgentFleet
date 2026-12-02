using Microsoft.Extensions.AI;

namespace AgentFleet.Tests;

public sealed class PlanGateTests : PlanTestBase
{
    private static readonly IReadOnlySet<string> ReadOnly = new HashSet<string> { "read_file", "search_files", "get_plan", "docs_search" };

    private static AITool Tool(string name) => AIFunctionFactory.Create(() => "x", name: name);

    private static ChatOptions AllTools() => new()
    {
        Tools =
        [
            Tool("read_file"), Tool("write_file"), Tool("edit_file"), Tool("run_command"), Tool("search_files"),
            Tool("docs_search"), Tool("propose_plan"), Tool("get_plan")
        ]
    };

    private static string[] Names(ChatOptions? options) => options!.Tools!.Select(tool => tool.Name).OrderBy(n => n).ToArray();

    private static ChatMessage User(string text) => new(ChatRole.User, text);

    private static ChatMessage ToolResult(string text) => new(ChatRole.Tool, [new FunctionResultContent("call", text)]);

    [Fact]
    public void With_plan_mode_off_everything_is_offered_except_the_plan_tools()
    {
        PlanGateResult gate = PlanGate.Evaluate(false, [User("hi")], Store);

        Assert.Equal(PlanPhase.Off, gate.Phase);
        Assert.Equal(
            ["docs_search", "edit_file", "read_file", "run_command", "search_files", "write_file"],
            Names(PlanGate.FilterTools(AllTools(), gate.Phase, ReadOnly)));
    }

    [Fact]
    public void With_no_plan_yet_only_read_only_tools_and_propose_plan_are_offered()
    {
        PlanGateResult gate = PlanGate.Evaluate(true, [User("build a thing")], Store);

        Assert.Equal(PlanPhase.Planning, gate.Phase);
        Assert.Null(gate.Plan);
        string[] offered = Names(PlanGate.FilterTools(AllTools(), gate.Phase, ReadOnly));
        Assert.Equal(["docs_search", "get_plan", "propose_plan", "read_file", "search_files"], offered);
        Assert.DoesNotContain("write_file", offered);
        Assert.DoesNotContain("edit_file", offered);
        Assert.DoesNotContain("run_command", offered);
    }

    [Fact]
    public void An_unapproved_plan_keeps_the_conversation_in_planning()
    {
        PlanRecord plan = NewPlan();

        PlanGateResult gate = PlanGate.Evaluate(true, [User("go"), ToolResult($"Plan saved. [plan:{plan.Id}]"), User("looks interesting, but change step 3")], Store);

        Assert.Equal(PlanPhase.Planning, gate.Phase);
        Assert.Equal(plan.Id, gate.Plan!.Id);
        Assert.Equal(PlanStatus.AwaitingApproval, Store.Get(plan.Id)!.Status);
    }

    [Theory]
    [InlineData("APPROVE")]
    [InlineData("approve.")]
    [InlineData("  Confirm  ")]
    [InlineData("go ahead!")]
    [InlineData("proceed")]
    public void An_approval_word_from_the_user_approves_the_plan_in_code(string reply)
    {
        PlanRecord plan = NewPlan();

        PlanGateResult gate = PlanGate.Evaluate(true, [ToolResult($"Plan saved. [plan:{plan.Id}]"), User(reply)], Store);

        Assert.Equal(PlanPhase.Executing, gate.Phase);
        Assert.Equal(PlanStatus.Approved, Store.Get(plan.Id)!.Status);
    }

    [Theory]
    [InlineData("approve the idea but change step 3")]
    [InlineData("I do not approve")]
    [InlineData("what does approve do?")]
    [InlineData("")]
    public void Anything_but_a_plain_approval_is_feedback_not_a_go_ahead(string reply)
    {
        PlanRecord plan = NewPlan();

        PlanGateResult gate = PlanGate.Evaluate(true, [ToolResult($"[plan:{plan.Id}]"), User(reply)], Store);

        Assert.Equal(PlanPhase.Planning, gate.Phase);
        Assert.Equal(PlanStatus.AwaitingApproval, Store.Get(plan.Id)!.Status);
    }

    [Fact]
    public void An_approved_plan_puts_chat_in_read_only_monitor_mode_because_the_runner_does_the_work()
    {
        PlanRecord plan = Store.Approve(NewPlan().Id)!;

        PlanGateResult gate = PlanGate.Evaluate(true, [User("start"), ToolResult($"[plan:{plan.Id}]"), User("continue")], Store);

        Assert.Equal(PlanPhase.Executing, gate.Phase);
        string[] offered = Names(PlanGate.FilterTools(AllTools(), gate.Phase, ReadOnly));
        Assert.Equal(["docs_search", "get_plan", "read_file", "search_files"], offered);
        Assert.DoesNotContain("write_file", offered);
        Assert.DoesNotContain("run_command", offered);
        Assert.DoesNotContain("propose_plan", offered);
    }

    [Fact]
    public void The_marker_in_a_user_message_is_enough_to_find_the_plan()
    {
        PlanRecord plan = Store.Approve(NewPlan().Id)!;

        PlanGateResult gate = PlanGate.Evaluate(true, [User($"Plan approved [plan:{plan.Id}]. Execute it.")], Store);

        Assert.Equal(PlanPhase.Executing, gate.Phase);
    }

    [Theory]
    [InlineData(PlanStatus.Done)]
    [InlineData(PlanStatus.Rejected)]
    public void A_finished_or_rejected_plan_does_not_unlock_further_changes(string status)
    {
        PlanRecord plan = NewPlan();
        Store.Update(plan.Id, p => p with { Status = status });

        PlanGateResult gate = PlanGate.Evaluate(true, [ToolResult($"[plan:{plan.Id}]"), User("also add logging")], Store);

        Assert.Equal(PlanPhase.Planning, gate.Phase);
    }

    [Fact]
    public void A_blocked_plan_can_be_resumed_by_approving_again()
    {
        PlanRecord plan = NewPlan();
        Store.Update(plan.Id, p => p with { Status = PlanStatus.Blocked });

        PlanGateResult gate = PlanGate.Evaluate(true, [ToolResult($"[plan:{plan.Id}]"), User("approve")], Store);

        Assert.Equal(PlanPhase.Executing, gate.Phase);
    }

    [Fact]
    public void Filtering_leaves_the_original_options_untouched_and_handles_no_tools()
    {
        ChatOptions original = AllTools();

        PlanGate.FilterTools(original, PlanPhase.Planning, ReadOnly);

        Assert.Equal(8, original.Tools!.Count);
        Assert.Null(PlanGate.FilterTools(null, PlanPhase.Planning, ReadOnly));
        Assert.Equal(6, PlanGate.FilterTools(original, PlanPhase.Off, ReadOnly)!.Tools!.Count);
        Assert.Equal(8, original.Tools.Count);
    }
}
