namespace AgentFleet.Tests;

/// <summary>
/// The rewrite rung when a reply gives a file back exactly as the step already holds it: the round is logged as unchanged, the
/// next request says so, and two such rounds in a row end the stage.
/// </summary>
public sealed partial class PlanRunnerTests
{
    private const string UnchangedEventText = "The reply held no whole file of this step to write. Not written:";

    private static int RewritePrompts(FakeStepAgent agent) =>
        agent.Calls.Count(call => call.Prompt.StartsWith("The task:", StringComparison.Ordinal));

    [Fact]
    public async Task Two_rewrite_rounds_in_a_row_that_give_the_file_back_unchanged_end_the_stage()
    {
        File.WriteAllText(SourceFile, "OLD-CONTENT");
        string name = Path.GetFileName(SourceFile);

        (PlanRecord after, FakeStepAgent agent) = await StuckOnSmallWorker(_ => Listed(name, "OLD-CONTENT"));

        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Equal(2, RewritePrompts(agent));
        Assert.Equal(2, after.Events!.Count(runEvent => runEvent.Kind == "file-rewrite" && runEvent.Detail.StartsWith(UnchangedEventText, StringComparison.Ordinal)));
        Assert.Equal("OLD-CONTENT", File.ReadAllText(SourceFile));
    }

    [Fact]
    public async Task A_reply_that_differs_only_in_line_endings_and_trailing_blanks_counts_as_unchanged()
    {
        File.WriteAllText(SourceFile, "line one\r\nline two");
        string name = Path.GetFileName(SourceFile);

        (PlanRecord after, FakeStepAgent agent) = await StuckOnSmallWorker(_ => Listed(name, "line one  \nline two\n"));

        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Equal(2, RewritePrompts(agent));
        Assert.Equal("line one\r\nline two", File.ReadAllText(SourceFile));
    }

    [Fact]
    public async Task A_changed_reply_between_unchanged_ones_starts_the_count_again()
    {
        File.WriteAllText(SourceFile, "OLD-CONTENT");
        string name = Path.GetFileName(SourceFile);

        (PlanRecord after, FakeStepAgent agent) = await StuckOnSmallWorker(round => round switch
        {
            1 or 3 => Listed(name, "OLD-CONTENT"),
            2 => Listed(name, "still wrong"),
            _ => Listed(name, "fixed")
        });

        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(4, RewritePrompts(agent));
    }

    [Fact]
    public async Task The_request_after_an_unchanged_reply_says_that_nothing_changed()
    {
        File.WriteAllText(SourceFile, "OLD-CONTENT");
        string name = Path.GetFileName(SourceFile);

        (_, FakeStepAgent agent) = await StuckOnSmallWorker(round => round == 1 ? Listed(name, "OLD-CONTENT") : Listed(name, "fixed"));

        string[] prompts = [.. agent.Calls.Select(call => call.Prompt).Where(prompt => prompt.StartsWith("The task:", StringComparison.Ordinal))];
        Assert.Equal(2, prompts.Length);
        Assert.DoesNotContain(RewriteFileRules.UnchangedNote, prompts[0], StringComparison.Ordinal);
        Assert.Contains(RewriteFileRules.UnchangedNote, prompts[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_note_is_left_out_once_a_later_reply_changed_the_file()
    {
        File.WriteAllText(SourceFile, "OLD-CONTENT");
        string name = Path.GetFileName(SourceFile);

        (_, FakeStepAgent agent) = await StuckOnSmallWorker(round => round switch
        {
            1 => Listed(name, "OLD-CONTENT"),
            2 => Listed(name, "still wrong"),
            _ => Listed(name, "fixed")
        });

        string[] prompts = [.. agent.Calls.Select(call => call.Prompt).Where(prompt => prompt.StartsWith("The task:", StringComparison.Ordinal))];
        Assert.Equal(3, prompts.Length);
        Assert.Contains(RewriteFileRules.UnchangedNote, prompts[1], StringComparison.Ordinal);
        Assert.DoesNotContain(RewriteFileRules.UnchangedNote, prompts[2], StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unchanged_round_followed_by_a_round_with_only_unlisted_files_does_not_end_the_stage()
    {
        File.WriteAllText(SourceFile, "OLD-CONTENT");
        string name = Path.GetFileName(SourceFile);

        (PlanRecord after, FakeStepAgent agent) = await StuckOnSmallWorker(round => round switch
        {
            1 => Listed(name, "OLD-CONTENT"),
            2 => Unlisted,
            _ => Listed(name, "fixed")
        });

        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(3, RewritePrompts(agent));
    }

    [Fact]
    public async Task A_round_with_only_unlisted_files_followed_by_an_unchanged_round_does_not_end_the_stage()
    {
        File.WriteAllText(SourceFile, "OLD-CONTENT");
        string name = Path.GetFileName(SourceFile);

        (PlanRecord after, FakeStepAgent agent) = await StuckOnSmallWorker(round => round switch
        {
            1 => Unlisted,
            2 => Listed(name, "OLD-CONTENT"),
            _ => Listed(name, "fixed")
        });

        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(3, RewritePrompts(agent));
    }
}
