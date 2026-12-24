using Microsoft.Extensions.AI;

namespace AgentFleet.Tests;

/// <summary>
/// A worker that runs the identical command again and again with no file changed in between is told so on the third run and has
/// its round ended on the fifth. A successful edit or a different command starts the count again; a read does not.
/// </summary>
[Collection(ContextTestBase.SqliteRecordCollection)]
public sealed class RepeatedRunWatchTests : ContextTestBase
{
    private const string Command = "node --test test/alerts.test.ts";

    [Fact]
    public void The_third_identical_run_gets_a_note_and_the_fifth_stops_the_round()
    {
        var watch = new RepeatedRunWatch();

        Assert.Equal(RepeatedRunAction.None, watch.Observe("run_command", Command, true).Action);
        Assert.Equal(RepeatedRunAction.None, watch.Observe("run_command", Command, true).Action);
        RepeatedRunDecision third = watch.Observe("run_command", Command, true);
        Assert.Equal(RepeatedRunAction.Note, third.Action);
        Assert.Equal(3, third.Repeats);
        Assert.Contains("change a file", third.Note, StringComparison.Ordinal);
        Assert.Equal(RepeatedRunAction.Note, watch.Observe("run_command", Command, true).Action);
        Assert.Equal(RepeatedRunAction.Stop, watch.Observe("run_command", Command, true).Action);
    }

    [Fact]
    public void Whitespace_differences_do_not_make_a_command_different()
    {
        var watch = new RepeatedRunWatch();

        watch.Observe("run_command", Command, true);
        watch.Observe("run_command", "  node   --test\ttest/alerts.test.ts ", true);

        Assert.Equal(RepeatedRunAction.Note, watch.Observe("run_command", "node --test  test/alerts.test.ts", true).Action);
    }

    [Theory]
    [InlineData("edit_file")]
    [InlineData("write_file")]
    public void A_successful_edit_between_runs_starts_the_count_again(string editTool)
    {
        var watch = new RepeatedRunWatch();
        watch.Observe("run_command", Command, true);
        watch.Observe("run_command", Command, true);

        watch.Observe(editTool, null, true);

        Assert.Equal(RepeatedRunAction.None, watch.Observe("run_command", Command, true).Action);
        Assert.Equal(RepeatedRunAction.None, watch.Observe("run_command", Command, true).Action);
        Assert.Equal(RepeatedRunAction.Note, watch.Observe("run_command", Command, true).Action);
    }

    [Fact]
    public void An_edit_that_failed_does_not_start_the_count_again()
    {
        var watch = new RepeatedRunWatch();
        watch.Observe("run_command", Command, true);
        watch.Observe("run_command", Command, true);

        watch.Observe("edit_file", null, false);

        Assert.Equal(RepeatedRunAction.Note, watch.Observe("run_command", Command, true).Action);
    }

    [Fact]
    public void Runs_that_differ_only_in_their_output_filter_get_a_note_but_never_end_the_round()
    {
        var watch = new RepeatedRunWatch();
        string[] filters = ["", " 2>&1", " 2>&1 | Select-String -Pattern \"(✖|✔|#)\" | Select-Object -First 20", " | tail -50", " 2>&1 | grep fail", " | head -5"];

        RepeatedRunAction[] actions = [.. filters.Select(filter => watch.Observe("run_command", Command + filter, true).Action)];

        Assert.Equal([RepeatedRunAction.None, RepeatedRunAction.None, .. Enumerable.Repeat(RepeatedRunAction.Note, 4)], actions);
        Assert.Contains($"`{Command}` has now run 7 times", watch.Observe("run_command", Command, true).Note, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("npm run build | tail -5 && npm test", "npm run build | tail -5 && npm run lint", "npm run build | tail -5; git status")]
    [InlineData("git ls-files | grep limits | xargs node --test", "git ls-files | grep board | xargs node --test", "git ls-files | grep tax | xargs node --test")]
    [InlineData("npm run build | tail -5\nnpm test", "npm run build | tail -5\nnpm run lint", "npm run build | tail -5\ngit status")]
    [InlineData("node a.js | node b.js", "node a.js | node c.js", "node a.js | node d.js")]
    [InlineData("node --test a.test.ts | tail -5", "node --test b.test.ts | tail -5", "node --test c.test.ts | tail -5")]
    public void Different_work_is_not_taken_for_a_different_filter(params string[] commands)
    {
        var watch = new RepeatedRunWatch();

        Assert.All(commands, command => Assert.Equal(RepeatedRunAction.None, watch.Observe("run_command", command, true).Action));
    }

    [Fact]
    public void A_different_command_in_between_means_the_runs_are_not_in_a_row()
    {
        var watch = new RepeatedRunWatch();
        for (int i = 0; i < 4; i++)
        {
            Assert.Equal(RepeatedRunAction.None, watch.Observe("run_command", Command, true).Action);
            Assert.Equal(RepeatedRunAction.None, watch.Observe("run_command", "git status", true).Action);
        }
    }

    [Fact]
    public void Reads_between_identical_runs_neither_count_nor_reset()
    {
        var watch = new RepeatedRunWatch();
        watch.Observe("run_command", Command, true);
        watch.Observe("read_file", null, true);
        watch.Observe("run_command", Command, true);
        watch.Observe("search_files", null, true);

        Assert.Equal(RepeatedRunAction.Note, watch.Observe("run_command", Command, true).Action);
    }

    [Fact]
    public async Task The_invoker_adds_the_note_to_the_third_result_and_ends_the_turn_on_the_fifth()
    {
        AITool runCommand = AIFunctionFactory.Create(string (string command, string? workingDirectory = null) => "Exit code: 1\nfail", "run_command", "Runs a command.");
        var model = ScriptedToolCallModel.RunCommands(Enumerable.Repeat(Command, 8).ToArray());
        IChatClient client = FunctionLoop(model, NewInvoker(null, plansSubfolder: "plans-repeated-run"));
        var chatOptions = new ChatOptions
        {
            Tools = [runCommand],
            AdditionalProperties = new AdditionalPropertiesDictionary
            {
                [FleetRoutingChatClient.RunnerTierKey] = "standard",
                [StepToolActivity.Key] = new StepToolActivity()
            }
        };
        using IDisposable scope = Scope(NewContextId());

        ChatResponse response = await client.GetResponseAsync("go", chatOptions, CancellationToken.None);

        List<string> results = [.. response.Messages.SelectMany(message => message.Contents).OfType<FunctionResultContent>()
            .Select(result => result.Result?.ToString() ?? string.Empty)];
        Assert.Equal(5, results.Count);
        Assert.DoesNotContain("repeated-run guard", results[1], StringComparison.Ordinal);
        Assert.Contains("run 3 times in a row", results[2], StringComparison.Ordinal);
        Assert.Contains("round ends here", results[4], StringComparison.Ordinal);
        Assert.Equal(5, model.Requests);
    }
}
