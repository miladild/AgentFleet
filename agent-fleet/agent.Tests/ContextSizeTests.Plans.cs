using Microsoft.Extensions.AI;

namespace AgentFleet.Tests;

public sealed partial class ContextSizeTests
{
    [Fact]
    public void The_newest_check_follow_up_stays_whole_while_older_ones_are_shortened()
    {
        List<ChatMessage> conversation = [new(ChatRole.System, "You carry out one plan step."), new(ChatRole.User, "Implement the holidays. " + new string('t', 2_000))];
        AddRounds(conversation, 8, "early", 6_000);
        conversation.Add(CheckFollowUp(2, 6_000));
        AddRounds(conversation, 8, "middle", 6_000);
        ChatMessage newest = CheckFollowUp(3, 5_000);
        conversation.Add(newest);
        AddRounds(conversation, 4, "late", 6_000);

        IReadOnlyList<ChatMessage> fitted = ContextSizeChatClient.FitToWindow(conversation, null, 12_000, 1.0);

        Assert.True(ContextSizeChatClient.EstimateTokens(fitted, null) <= 12_000);
        Assert.Equal(newest.Text, fitted.Single(message => message.Text.StartsWith("Round 3:", StringComparison.Ordinal)).Text);
        Assert.Contains(fitted, message => message.Text.StartsWith("Round 2:", StringComparison.Ordinal) && message.Text.EndsWith(ContextSizeChatClient.RemovedMarker, StringComparison.Ordinal));
        AssertCallsAreWholeAndAnswered(fitted, conversation);
    }

    [Fact]
    public void The_newest_check_follow_up_stays_whole_when_the_first_pass_cannot_fit_and_the_latest_turns_are_shortened()
    {
        // The first pass never touches the latest six messages, so here it cannot fit and the second pass runs over the turns
        // around the follow-up. The follow-up is one of those turns and must still come out whole.
        List<ChatMessage> conversation = [new(ChatRole.System, "You carry out one plan step."), new(ChatRole.User, "Implement the holidays. " + new string('t', 2_000))];
        AddRounds(conversation, 2, "early", 6_000);
        AddRounds(conversation, 1, "before", 6_000);
        ChatMessage newest = CheckFollowUp(3, 5_000);
        conversation.Add(newest);
        AddRounds(conversation, 2, "after", 6_000);

        IReadOnlyList<ChatMessage> fitted = ContextSizeChatClient.FitToWindow(conversation, null, 5_800, 1.0);

        Assert.True(ContextSizeChatClient.EstimateTokens(fitted, null) <= 5_800);
        Assert.Equal(newest.Text, fitted.Single(message => message.Text.StartsWith("Round 3:", StringComparison.Ordinal)).Text);
        AssertCallsAreWholeAndAnswered(fitted, conversation);
    }

    [Fact]
    public void A_single_check_follow_up_stays_whole()
    {
        List<ChatMessage> conversation = [new(ChatRole.System, "You carry out one plan step."), new(ChatRole.User, "Implement the holidays. " + new string('t', 2_000))];
        AddRounds(conversation, 3, "early", 6_000);
        ChatMessage only = CheckFollowUp(2, 5_000);
        conversation.Add(only);
        AddRounds(conversation, 4, "late", 6_000);

        IReadOnlyList<ChatMessage> fitted = ContextSizeChatClient.FitToWindow(conversation, null, 12_000, 1.0);

        Assert.True(ContextSizeChatClient.EstimateTokens(fitted, null) <= 12_000);
        Assert.Equal(only.Text, fitted.Single(message => message.Text.StartsWith("Round 2:", StringComparison.Ordinal)).Text);
        AssertCallsAreWholeAndAnswered(fitted, conversation);
    }
}
