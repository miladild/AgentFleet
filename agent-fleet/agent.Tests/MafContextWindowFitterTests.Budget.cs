#pragma warning disable MAAI001

using Microsoft.Extensions.AI;

namespace AgentFleet.Tests;

public sealed partial class MafContextWindowFitterTests
{
    // Extreme budget still returns without throwing.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task I6_extreme_budget_no_throw(bool collapse)
    {
        var fitter = new MafContextWindowFitter(collapse);
        var input = new List<ChatMessage>
        {
            new(ChatRole.System, new string('s', 5_000)),
            new(ChatRole.User, new string('t', 5_000)),
        };

        IReadOnlyList<ChatMessage> fitted = await fitter.FitAsync(input, null, 1_000, 1.0, CancellationToken.None);

        Assert.NotNull(fitted);
        Assert.True(fitted.Count > 0);
    }

    // Prefix stability - changing gradually over growing conversations.
    [Fact]
    public async Task I7_prefix_stability_growing()
    {
        int classicChanges = 0, truncateChanges = 0, collapseChanges = 0;
        int classicCompacted = 0, truncateCompacted = 0, collapseCompacted = 0;

        string? classicPrefix = null, truncatePrefix = null, collapsePrefix = null;

        for (int rounds = 8; rounds <= 35; rounds++)
        {
            List<ChatMessage> input = ContextWindowTestHelper.BuildConversation(rounds);

            var classic = ClassicContextWindowFitter.Instance;
            IReadOnlyList<ChatMessage> cf = await classic.FitAsync(input, null, 20_000, 1.0, CancellationToken.None);
            string cp = string.Join("\n", cf.Skip(2).Take(5).Select(ContextWindowTestHelper.Signature));
            if (!ReferenceEquals(cf, input))
            {
                classicCompacted++;
                if (classicPrefix != null && classicPrefix != cp) classicChanges++;
                classicPrefix = cp;
            }

            var truncate = new MafContextWindowFitter(collapseToolResults: false);
            IReadOnlyList<ChatMessage> tf = await truncate.FitAsync(input, null, 20_000, 1.0, CancellationToken.None);
            string tp = string.Join("\n", tf.Skip(2).Take(5).Select(ContextWindowTestHelper.Signature));
            if (!ReferenceEquals(tf, input))
            {
                truncateCompacted++;
                if (truncatePrefix != null && truncatePrefix != tp) truncateChanges++;
                truncatePrefix = tp;
            }

            var collapse = new MafContextWindowFitter(collapseToolResults: true);
            IReadOnlyList<ChatMessage> cof = await collapse.FitAsync(input, null, 20_000, 1.0, CancellationToken.None);
            string cop = string.Join("\n", cof.Skip(2).Take(5).Select(ContextWindowTestHelper.Signature));
            if (!ReferenceEquals(cof, input))
            {
                collapseCompacted++;
                if (collapsePrefix != null && collapsePrefix != cop) collapseChanges++;
                collapsePrefix = cop;
            }
        }

        _output.WriteLine($"classic:      {classicCompacted} compacted, {classicChanges} prefix changes");
        _output.WriteLine($"maf-truncate: {truncateCompacted} compacted, {truncateChanges} prefix changes");
        _output.WriteLine($"maf-collapse: {collapseCompacted} compacted, {collapseChanges} prefix changes");

        if (truncateCompacted > 0)
            Assert.True(truncateChanges <= truncateCompacted / 2.0);
        if (collapseCompacted > 0)
            Assert.True(collapseChanges <= collapseCompacted / 2.0);
    }

    // I6b: Floor test - tight budget leaves only preserved parts.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task I6b_only_preserved_parts_remain_under_tight_budget(bool collapse)
    {
        var fitter = new MafContextWindowFitter(collapse);
        List<ChatMessage> input = ContextWindowTestHelper.BuildConversation(30);
        var head = input.Take(2).ToList();
        int budget = ContextSizeChatClient.EstimateTokens(head, null) + 100;

        IReadOnlyList<ChatMessage> fitted = await fitter.FitAsync(input, null, budget, 1.0, CancellationToken.None);

        Assert.Equal(0, fitter.FallbackCount);
        Assert.NotSame(fitted, input);

        // First two messages match
        Assert.Equal(ContextWindowTestHelper.Signature(fitted[0]), ContextWindowTestHelper.Signature(input[0]));
        Assert.Equal(ContextWindowTestHelper.Signature(fitted[1]), ContextWindowTestHelper.Signature(input[1]));

        // Three whole groups do not fit this budget, so only the last call and its result are sure to be whole.
        Assert.True(fitted.Count >= 4);
        for (int i = 0; i < 2; i++)
        {
            Assert.Equal(
                ContextWindowTestHelper.Signature(fitted[fitted.Count - 2 + i]),
                ContextWindowTestHelper.Signature(input[input.Count - 2 + i]));
        }

        // For maf-truncate, should be 2 + 2
        if (!collapse)
        {
            Assert.Equal(4, fitted.Count);
        }
    }

    // The newest check follow-up of a plan step says what is still failing; losing it left a worker re-reading files and
    // running the check again to find out. An older one may go.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_newest_check_follow_up_stays_in_the_conversation_where_it_was(bool collapse)
    {
        const string marker = " [plan:0123456789abcdef0123456789abcdef]";
        var fitter = new MafContextWindowFitter(collapse);
        List<ChatMessage> input = ContextWindowTestHelper.BuildConversation(8);
        input.Add(new ChatMessage(ChatRole.User, "Round 2: the check failed. OLD-OUTPUT" + marker));
        input.AddRange(ContextWindowTestHelper.BuildConversation(8, withSystem: false, withUser: false));
        var newest = new ChatMessage(ChatRole.User, "Round 3: the check failed. NEWEST-OUTPUT " + new string('o', 3_000) + marker);
        input.Add(newest);
        List<ChatMessage> after = ContextWindowTestHelper.BuildConversation(6, withSystem: false, withUser: false);
        input.AddRange(after);
        int budget = ContextSizeChatClient.EstimateTokens(input.Take(2).ToList(), null) + 6_000;

        IReadOnlyList<ChatMessage> fitted = await fitter.FitAsync(input, null, budget, 1.0, CancellationToken.None);

        Assert.Equal(0, fitter.FallbackCount);
        Assert.True(fitted.Count < input.Count);
        int at = Array.FindIndex(fitted.ToArray(), message => ReferenceEquals(message, newest));
        Assert.True(at >= 2, "the newest follow-up was left out");
        Assert.Single(fitted, message => ReferenceEquals(message, newest));
        // The turns that came after it still come after it.
        Assert.Equal(ContextWindowTestHelper.Signature(after[^1]), ContextWindowTestHelper.Signature(fitted[^1]));
        Assert.True(at < fitted.Count - 1);
        Assert.DoesNotContain(fitted, message => message.Text.Contains("OLD-OUTPUT", StringComparison.Ordinal) && message.Role == ChatRole.User);
    }

    // Three preserved turns that hold whole files can be more than the window by themselves. The older two are then shortened
    // too, and only the latest call and its result, which the model is acting on, are sure to stay whole.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Latest_turns_that_are_too_big_give_way_but_never_the_last_one(bool collapse)
    {
        var fitter = new MafContextWindowFitter(collapse);
        List<ChatMessage> input = ContextWindowTestHelper.BuildConversation(10, resultChars: 9_000);
        int budget = ContextSizeChatClient.EstimateTokens(input.Take(2).ToList(), null) + 5_000; // One turn is about 3 800.

        IReadOnlyList<ChatMessage> fitted = await fitter.FitAsync(input, null, budget, 1.0, CancellationToken.None);

        Assert.Equal(0, fitter.FallbackCount);
        Assert.True(ContextSizeChatClient.EstimateTokens(fitted, null) <= budget);
        Assert.Equal(ContextWindowTestHelper.Signature(input[^2]), ContextWindowTestHelper.Signature(fitted[^2]));
        Assert.Equal(ContextWindowTestHelper.Signature(input[^1]), ContextWindowTestHelper.Signature(fitted[^1]));
    }

    // Measured: keeping only the newest turn made a worker read two files in turn until its reads were spent, since reading
    // one pushed the other out. Whole turns give way only when the answer would have too little room, and two stay while
    // two fit.
    [Theory]
    [InlineData(true, 10_500, 3)] // Three turns are a little over the budget: the answer still has room.
    [InlineData(false, 10_500, 3)]
    [InlineData(true, 6_500, 2)] // Three turns leave too little room, two are enough.
    [InlineData(false, 6_500, 2)]
    public async Task Whole_latest_turns_give_way_only_as_far_as_the_answer_needs(bool collapse, int room, int whole)
    {
        var fitter = new MafContextWindowFitter(collapse);
        List<ChatMessage> input = ReadTurns();

        int budget = ContextSizeChatClient.EstimateTokens(input.Take(2).ToList(), null) + room; // One turn is about 3 620.

        IReadOnlyList<ChatMessage> fitted = await fitter.FitAsync(input, null, budget, 1.0, CancellationToken.None);

        Assert.Equal(0, fitter.FallbackCount);
        int kept = KeptWholeTurns(fitted);
        Assert.Equal(whole, kept);
    }

    // The newest check follow-up is the last message: with no later turn, it goes back at the end.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Newest_check_follow_up_that_is_last_stays_last(bool collapse)
    {
        const string marker = " [plan:0123456789abcdef0123456789abcdef]";
        var fitter = new MafContextWindowFitter(collapse);
        List<ChatMessage> input = ContextWindowTestHelper.BuildConversation(30);
        var newest = new ChatMessage(ChatRole.User, "Round 9: the check failed again. " + new string('o', 3_000) + marker);
        input.Add(newest);

        IReadOnlyList<ChatMessage> fitted = await fitter.FitAsync(input, null, 20_000, 1.0, CancellationToken.None);

        Assert.Equal(0, fitter.FallbackCount);
        Assert.NotSame(fitted, input);
        Assert.Same(newest, fitted[^1]);
        Assert.Single(fitted, message => ReferenceEquals(message, newest));
    }

    // When even two whole turns are more than the answer can spare, only the newest one stays whole.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Whole_latest_turns_fall_back_to_the_newest_one_when_two_do_not_fit(bool collapse)
    {
        var fitter = new MafContextWindowFitter(collapse);
        List<ChatMessage> input = ReadTurns();

        int budget = ContextSizeChatClient.EstimateTokens(input.Take(2).ToList(), null) + 2_000; // One turn is about 3 620.

        IReadOnlyList<ChatMessage> fitted = await fitter.FitAsync(input, null, budget, 1.0, CancellationToken.None);

        Assert.Equal(0, fitter.FallbackCount);
        int kept = KeptWholeTurns(fitted);
        Assert.Equal(1, kept);
    }

    // Measured: a closing note after the conversation was kept as the newest turn, and the result the model had just asked for
    // was dropped, so it read the same file again. That happens when the task
    // leaves room for one turn only, as it does on a server that counts more tokens than the estimate (the scale).
    [Theory]
    [InlineData(true, 1.0)]
    [InlineData(false, 1.0)]
    [InlineData(true, 1.5)]
    [InlineData(false, 1.5)]
    public async Task The_newest_result_and_the_closing_note_both_stay(bool collapse, double scale)
    {
        const int budget = 20_480;
        for (int rounds = 1; rounds <= 20; rounds++)
        {
            var fitter = new MafContextWindowFitter(collapse);
            List<ChatMessage> conversation = LargeTaskWithReads(rounds);
            IReadOnlyList<ChatMessage> input = ContextInjection.ApplyTail(conversation, "The last check failed.");

            IReadOnlyList<ChatMessage> fitted = await fitter.FitAsync(input, null, budget, scale, CancellationToken.None);

            Assert.Equal(0, fitter.FallbackCount);
            Assert.Same(input[^1], fitted[^1]);
            Assert.Single(fitted, ContextInjection.IsTail);
            Assert.Equal(ContextWindowTestHelper.Signature(conversation[^1]), ContextWindowTestHelper.Signature(fitted[^2]));
            Assert.Equal(ContextWindowTestHelper.Signature(conversation[^2]), ContextWindowTestHelper.Signature(fitted[^3]));
            Assert.Equal(CallIds<FunctionCallContent>(fitted, call => call.CallId), CallIds<FunctionResultContent>(fitted, result => result.CallId));
        }
    }

    // The note is counted with the pinned messages: a long one makes more old turns give way instead of going over the budget.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_long_closing_note_counts_against_the_budget(bool collapse)
    {
        var fitter = new MafContextWindowFitter(collapse);
        List<ChatMessage> conversation = ContextWindowTestHelper.BuildConversation(30);
        IReadOnlyList<ChatMessage> input = ContextInjection.ApplyTail(conversation, new string('n', 20_000));

        IReadOnlyList<ChatMessage> fitted = await fitter.FitAsync(input, null, 20_000, 1.0, CancellationToken.None);

        Assert.Equal(0, fitter.FallbackCount);
        Assert.Same(input[^1], fitted[^1]);
        Assert.Equal(ContextWindowTestHelper.Signature(conversation[^1]), ContextWindowTestHelper.Signature(fitted[^2]));
        Assert.True(ContextSizeChatClient.EstimateTokens(fitted, null) <= 20_000);
    }

    // The newest check follow-up keeps its place before the note.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_closing_note_stays_after_the_newest_check_follow_up(bool collapse)
    {
        var fitter = new MafContextWindowFitter(collapse);
        List<ChatMessage> conversation = ContextWindowTestHelper.BuildConversation(30);
        var followUp = new ChatMessage(ChatRole.User, "Round 9: the check failed again. [plan:0123456789abcdef0123456789abcdef]");
        conversation.Add(followUp);
        IReadOnlyList<ChatMessage> input = ContextInjection.ApplyTail(conversation, "The last check failed.");

        IReadOnlyList<ChatMessage> fitted = await fitter.FitAsync(input, null, 20_000, 1.0, CancellationToken.None);

        Assert.Equal(0, fitter.FallbackCount);
        Assert.NotSame(fitted, input);
        Assert.Same(followUp, fitted[^2]);
        Assert.Same(input[^1], fitted[^1]);
    }
}
