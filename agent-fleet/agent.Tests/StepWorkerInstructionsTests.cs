using Microsoft.Extensions.AI;

namespace AgentFleet.Tests;

/// <summary>The short system text a model carrying out one plan step receives instead of the chat agent's.</summary>
public sealed class StepWorkerInstructionsTests
{
    private static readonly string[] EveryKnownTool =
    [
        "read_file", "write_file", "edit_file", "list_directory", "find_files", "search_files", "project_overview", "move_file",
        "delete_file", "run_command", "run_git_command", "get_plan", "search_context", "report_blocker", TestDispute.Tool,
        "propose_check", "web_search", "web_fetch", "http_request", "run_sandboxed_code", "validate_diagram", "record_decision",
        "propose_plan"
    ];

    private static string[] OfferedTo(string? role) =>
        [.. EveryKnownTool.Where(tool => PlanRunnerToolPolicy.Offers(tool, fromRunner: true, role, disputeOffered: true, webOffered: false))];

    private static ChatOptions OptionsWith(string instructions, IEnumerable<string> tools) => new()
    {
        Instructions = instructions,
        Tools = [.. tools.Select(name => (AITool)AIFunctionFactory.Create(() => "x", name))]
    };

    [Fact]
    public void Step_worker_text_is_shorter_than_half_the_chat_text()
    {
        string text = StepWorkerInstructions.Build(OfferedTo(null));
        Assert.True(text.Length * 2 < AgentInstructions.Build().Length, $"{text.Length} characters against {AgentInstructions.Build().Length}");
        Assert.True(text.Length < 1500);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(PlanRunnerToolPolicy.TestWriterRole)]
    public void Step_worker_text_mentions_no_tool_the_policy_does_not_offer(string? role)
    {
        string[] offered = OfferedTo(role);
        string text = StepWorkerInstructions.Build(offered);
        foreach (string tool in EveryKnownTool.Except(offered))
        {
            Assert.DoesNotContain(tool, text, StringComparison.Ordinal);
        }

        foreach (string tool in offered)
        {
            Assert.Contains(tool, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Step_worker_text_leaves_out_advice_for_tools_that_are_not_offered()
    {
        string text = StepWorkerInstructions.Build(["read_file", "edit_file"]);
        Assert.DoesNotContain("write_file", text, StringComparison.Ordinal);
        Assert.DoesNotContain("run_command", text, StringComparison.Ordinal);
        Assert.DoesNotContain("report_blocker", text, StringComparison.Ordinal);
        Assert.Contains("edit_file", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_step_request_gets_the_step_text_and_keeps_what_follows_the_chat_text()
    {
        string chat = AgentInstructions.Build();
        ChatOptions options = OptionsWith(chat + "\nPATHS", ["read_file", "edit_file"]);

        ChatOptions? sent = FleetRoutingChatClient.ForRole(null, options, fromRunner: true);

        Assert.NotNull(sent);
        Assert.DoesNotContain("run_sandboxed_code", sent.Instructions, StringComparison.Ordinal);
        Assert.EndsWith("\nPATHS", sent.Instructions, StringComparison.Ordinal);
        Assert.Equal(chat + "\nPATHS", options.Instructions);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(PlanRunnerToolPolicy.StepReviewRole, true)]
    [InlineData(PlanRunnerToolPolicy.TestRulingRole, true)]
    [InlineData(PlanRunnerToolPolicy.CheckAuditRole, true)]
    public void Chat_requests_and_review_roles_keep_the_chat_text(string? role, bool fromRunner)
    {
        ChatOptions options = OptionsWith(AgentInstructions.Build(), ["read_file"]);

        Assert.Same(options, FleetRoutingChatClient.ForRole(role, options, fromRunner));
    }

    [Fact]
    public void The_chat_text_is_the_one_the_golden_pins()
    {
        // The golden test pins the exact characters; this guards the size the step text is measured against.
        Assert.InRange(AgentInstructions.Build().Length, 4000, 5000);
    }
}
