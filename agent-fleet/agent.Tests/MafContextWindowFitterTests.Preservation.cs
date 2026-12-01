#pragma warning disable MAAI001

using Microsoft.Extensions.AI;

namespace AgentFleet.Tests;

public sealed partial class MafContextWindowFitterTests
{
    // Same instance when conversation fits.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task I1_same_instance_when_fits(bool collapse)
    {
        var fitter = new MafContextWindowFitter(collapse);
        IReadOnlyList<ChatMessage> input = [new ChatMessage(ChatRole.User, new string('x', 1_000))];

        IReadOnlyList<ChatMessage> fitted = await fitter.FitAsync(input, null, 10_000, 1.0, CancellationToken.None);

        Assert.Same(fitted, input);
    }

    // System and task messages are always present and unchanged.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task I2_system_and_task_present_and_unchanged(bool collapse)
    {
        var fitter = new MafContextWindowFitter(collapse);
        List<ChatMessage> input = ContextWindowTestHelper.BuildConversation(35);

        IReadOnlyList<ChatMessage> fitted = await fitter.FitAsync(input, null, 20_000, 1.0, CancellationToken.None);

        // Must compact with this budget
        Assert.NotSame(fitted, input);

        // System and task are present
        Assert.True(fitted.Count >= 2);
        Assert.Equal(ChatRole.System, fitted[0].Role);
        Assert.Equal(ChatRole.User, fitted[1].Role);

        // Unchanged by signature
        Assert.Equal(ContextWindowTestHelper.Signature(fitted[0]), ContextWindowTestHelper.Signature(input[0]));
        Assert.Equal(ContextWindowTestHelper.Signature(fitted[1]), ContextWindowTestHelper.Signature(input[1]));
    }

    // Original list not mutated.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task I3_original_not_mutated(bool collapse)
    {
        var fitter = new MafContextWindowFitter(collapse);
        List<ChatMessage> input = ContextWindowTestHelper.BuildConversation(20);

        var sigs = input.Select(ContextWindowTestHelper.Signature).ToList();
        IReadOnlyList<ChatMessage> fitted = await fitter.FitAsync(input, null, 8_000, 1.0, CancellationToken.None);

        Assert.Equal(sigs.Count, input.Count);
        for (int i = 0; i < input.Count; i++)
        {
            Assert.Equal(sigs[i], ContextWindowTestHelper.Signature(input[i]));
        }
    }

    // No orphans.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task I4_no_orphans(bool collapse)
    {
        var fitter = new MafContextWindowFitter(collapse);
        List<ChatMessage> input = ContextWindowTestHelper.BuildConversation(30);

        IReadOnlyList<ChatMessage> fitted = await fitter.FitAsync(input, null, 20_000, 1.0, CancellationToken.None);

        Assert.False(ContextWindowTestHelper.HasOrphans(fitted));
    }

    // Last call and result intact.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task I5_last_call_and_result_intact(bool collapse)
    {
        var fitter = new MafContextWindowFitter(collapse);
        List<ChatMessage> input = ContextWindowTestHelper.BuildConversation(30);

        IReadOnlyList<ChatMessage> fitted = await fitter.FitAsync(input, null, 20_000, 1.0, CancellationToken.None);

        // Last call and result present by signature
        Assert.Equal(ContextWindowTestHelper.Signature(fitted[^2]), ContextWindowTestHelper.Signature(input[^2]));
        Assert.Equal(ContextWindowTestHelper.Signature(fitted[^1]), ContextWindowTestHelper.Signature(input[^1]));
    }

    // FallbackCount zero on normal operation.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task I9_fallback_count_zero_normal(bool collapse)
    {
        var fitter = new MafContextWindowFitter(collapse);
        List<ChatMessage> input = ContextWindowTestHelper.BuildConversation(30);

        IReadOnlyList<ChatMessage> fitted = await fitter.FitAsync(input, null, 20_000, 1.0, CancellationToken.None);

        Assert.NotSame(fitted, input);
        Assert.Equal(0, fitter.FallbackCount);
    }

    // Edge case: no user message.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task No_user_message_head_system_only(bool collapse)
    {
        var fitter = new MafContextWindowFitter(collapse);
        List<ChatMessage> input = ContextWindowTestHelper.BuildConversation(30, withUser: false);

        IReadOnlyList<ChatMessage> fitted = await fitter.FitAsync(input, null, 20_000, 1.0, CancellationToken.None);

        Assert.NotSame(fitted, input);
        Assert.True(ContextSizeChatClient.EstimateTokens(fitted, null) <= 20_000);
        Assert.Equal(ChatRole.System, fitted[0].Role);
        Assert.Equal(ContextWindowTestHelper.Signature(fitted[0]), ContextWindowTestHelper.Signature(input[0]));
        Assert.Equal(ContextWindowTestHelper.Signature(fitted[^2]), ContextWindowTestHelper.Signature(input[^2]));
        Assert.Equal(ContextWindowTestHelper.Signature(fitted[^1]), ContextWindowTestHelper.Signature(input[^1]));
    }

    // Head pin edge test: system + assistant text + user task.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Head_pin_system_assistant_user(bool collapse)
    {
        var fitter = new MafContextWindowFitter(collapse);

        // Build conversation: System + Assistant text + User task + 35 rounds
        var base35 = ContextWindowTestHelper.BuildConversation(35, withSystem: false, withUser: false);
        var input = new List<ChatMessage>
        {
            new(ChatRole.System, "You are helpful."),
            new(ChatRole.Assistant, "Hello, how can I help?"),
            new(ChatRole.User, "TASK: implement compare and sort. " + new string('t', 1500))
        };
        input.AddRange(base35);

        IReadOnlyList<ChatMessage> fitted = await fitter.FitAsync(input, null, 20_000, 1.0, CancellationToken.None);

        Assert.NotSame(fitted, input);

        // Task message at index 2, present and unchanged
        Assert.True(fitted.Count > 2);
        Assert.Equal(ChatRole.User, fitted[2].Role);
        Assert.Equal(
            ContextWindowTestHelper.Signature(fitted[2]),
            ContextWindowTestHelper.Signature(input[2]));
    }

    // Over the budget, yet nothing can be removed: the same instance comes back, not a copy.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Nothing_removable_over_budget_returns_same_instance(bool collapse)
    {
        var fitter = new MafContextWindowFitter(collapse);
        var input = new List<ChatMessage>
        {
            new(ChatRole.System, "You are helpful."),
            new(ChatRole.User, "TASK: summarize the notes."),
            new(ChatRole.Assistant, new string('a', 4_000)),
        };

        IReadOnlyList<ChatMessage> fitted = await fitter.FitAsync(input, null, 500, 1.0, CancellationToken.None);

        Assert.Same(input, fitted);
        Assert.Equal(0, fitter.FallbackCount);
    }
}
