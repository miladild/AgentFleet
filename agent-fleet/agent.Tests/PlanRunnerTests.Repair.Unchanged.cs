namespace AgentFleet.Tests;

/// <summary>
/// The rewrite rung when a reply gives a file back exactly as the step already holds it: the round is logged as unchanged and
/// the first such round ends the stage.
/// </summary>
public sealed partial class PlanRunnerTestsRepair : PlanRunnerTestBase
{
    private const string UnchangedEventText = "The reply held no whole file of this step to write. Not written:";

    private static int RewritePrompts(FakeStepAgent agent) =>
        agent.Calls.Count(call => call.Prompt.StartsWith("The task:", StringComparison.Ordinal));

    [Fact]
    public async Task The_first_rewrite_round_that_gives_the_file_back_unchanged_ends_the_stage()
    {
        File.WriteAllText(SourceFile, "OLD-CONTENT");
        string name = Path.GetFileName(SourceFile);

        (PlanRecord after, FakeStepAgent agent) = await StuckOnSmallWorker(_ => Listed(name, "OLD-CONTENT"));

        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Equal(1, RewritePrompts(agent));
        Assert.Equal(1, after.Events!.Count(runEvent => runEvent.Kind == "file-rewrite" && runEvent.Detail.StartsWith(UnchangedEventText, StringComparison.Ordinal)));
        Assert.Equal("OLD-CONTENT", File.ReadAllText(SourceFile));
    }

    [Fact]
    public async Task A_reply_that_differs_only_in_line_endings_and_trailing_blanks_counts_as_unchanged()
    {
        File.WriteAllText(SourceFile, "line one\r\nline two");
        string name = Path.GetFileName(SourceFile);

        (PlanRecord after, FakeStepAgent agent) = await StuckOnSmallWorker(_ => Listed(name, "line one  \nline two\n"));

        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Equal(1, RewritePrompts(agent));
        Assert.Equal("line one\r\nline two", File.ReadAllText(SourceFile));
    }

    [Fact]
    public async Task An_unchanged_round_followed_by_a_round_with_only_unlisted_files_is_never_reached()
    {
        File.WriteAllText(SourceFile, "OLD-CONTENT");
        string name = Path.GetFileName(SourceFile);

        (PlanRecord after, FakeStepAgent agent) = await StuckOnSmallWorker(round => round switch
        {
            1 => Listed(name, "OLD-CONTENT"),
            2 => Unlisted,
            _ => Listed(name, "fixed")
        }, failureChanges: true);

        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Equal(1, RewritePrompts(agent));
    }

    [Fact]
    public async Task A_round_with_only_unlisted_files_followed_by_an_unchanged_round_ends_the_stage_at_the_unchanged_round()
    {
        File.WriteAllText(SourceFile, "OLD-CONTENT");
        string name = Path.GetFileName(SourceFile);

        (PlanRecord after, FakeStepAgent agent) = await StuckOnSmallWorker(round => round switch
        {
            1 => Unlisted,
            2 => Listed(name, "OLD-CONTENT"),
            _ => Listed(name, "fixed")
        }, failureChanges: true);

        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Equal(2, RewritePrompts(agent));
    }
}
