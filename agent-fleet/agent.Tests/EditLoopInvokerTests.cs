using Microsoft.Extensions.AI;

namespace AgentFleet.Tests;

/// <summary>
/// A step's model that edits a file and reruns its tests, and gets the same failing tests back each time, is told so on the second
/// run and has its turn ended on the third, with the round marked so the next one starts a new conversation. Calls that are not a
/// runner's test runs, and a round with no watch (the tests step of test-first mode), are left as they were.
/// </summary>
[Collection(ContextTestBase.SqliteRecordCollection)]
public sealed class EditLoopInvokerTests : ContextTestBase
{
    private const string Failing = "Exit code: 1\n--- stdout ---\n✖ rejects zero (1.2ms)\nℹ tests 3\nℹ fail 1\n";

    private static FunctionCallContent Call(int index, string tool, string argument, string value) =>
        new($"call-{index}", tool, new Dictionary<string, object?> { [argument] = value });

    // Edit, run, edit, run, ...: the runs are written differently each time, so only the failing tests make them the same.
    private static FunctionCallContent[] EditThenRun(int runs, params string[] commands)
    {
        var script = new List<FunctionCallContent>();
        for (int run = 0; run < runs; run++)
        {
            script.Add(Call(script.Count, "edit_file", "path", $"src/f{run}.ts"));
            script.Add(Call(script.Count, "run_command", "command", commands[run % commands.Length]));
        }

        return [.. script];
    }

    private async Task<(List<string> Results, ScriptedToolCallModel Model)> RunAsync(StepToolActivity? activity, bool runner, string output,
        IReadOnlyList<FunctionCallContent> script)
    {
        AITool[] tools =
        [
            AIFunctionFactory.Create(string (string command, string? workingDirectory = null) => output, "run_command", "Runs a command."),
            AIFunctionFactory.Create(string (string path) => "ok", "edit_file", "Edits a file.")
        ];
        var model = ScriptedToolCallModel.Script(script);
        IChatClient client = FunctionLoop(model, NewInvoker(null, plansSubfolder: "plans-edit-loop"));
        var properties = new AdditionalPropertiesDictionary();
        if (runner)
        {
            properties[FleetRoutingChatClient.RunnerTierKey] = "standard";
        }

        if (activity is not null)
        {
            properties[StepToolActivity.Key] = activity;
        }

        using IDisposable scope = Scope(NewContextId());
        ChatResponse response = await client.GetResponseAsync("go", new ChatOptions { Tools = tools, AdditionalProperties = properties }, CancellationToken.None);
        List<string> results = [.. response.Messages.SelectMany(message => message.Contents).OfType<FunctionResultContent>()
            .Select(result => result.Result?.ToString() ?? string.Empty)];
        return (results, model);
    }

    private static StepToolActivity Watched() => new() { EditLoop = new EditLoopWatch(3) };

    [Fact]
    public async Task The_third_test_run_with_the_same_failures_after_edits_ends_the_turn_and_marks_the_round()
    {
        StepToolActivity activity = Watched();

        (List<string> results, ScriptedToolCallModel model) = await RunAsync(activity, runner: true, Failing,
            EditThenRun(5, "node --test test/limits.test.ts", "node --test --test-force-exit test/limits.test.ts 2>&1 | tail -40", "npm test"));

        // edit, run, edit, run (note), edit, run (stop): six results, then the turn ended.
        Assert.Equal(6, results.Count);
        Assert.Equal(Failing, results[1]);
        Assert.Contains("[Fleet edit-loop guard] The same failing tests came back 2 times", results[3], StringComparison.Ordinal);
        Assert.DoesNotContain("round ends here", results[3], StringComparison.Ordinal);
        Assert.Contains("came back 3 times", results[5], StringComparison.Ordinal);
        Assert.Contains("This round ends here; the next round starts a new conversation with the last failure.", results[5], StringComparison.Ordinal);
        Assert.Equal(6, model.Requests);
        Assert.True(activity.EndedForEditLoop);
        Assert.Equal(["rejects zero"], activity.EditLoopNames);
    }

    [Fact]
    public async Task A_build_command_with_the_same_output_is_not_a_test_run()
    {
        StepToolActivity activity = Watched();

        (List<string> results, ScriptedToolCallModel model) = await RunAsync(activity, runner: true, Failing, EditThenRun(4, "npm run build"));

        Assert.Equal(8, results.Count);
        Assert.DoesNotContain(results, result => result.Contains("edit-loop guard", StringComparison.Ordinal));
        Assert.False(activity.EndedForEditLoop);
        Assert.Equal(9, model.Requests);
    }

    [Fact]
    public async Task A_round_without_the_watch_is_untouched()
    {
        // The tests step of test-first mode gets no watch: its tests are meant to fail while it writes them.
        var activity = new StepToolActivity();

        (List<string> results, ScriptedToolCallModel model) = await RunAsync(activity, runner: true, Failing, EditThenRun(4, "node --test test/limits.test.ts"));

        Assert.Equal(8, results.Count);
        Assert.DoesNotContain(results, result => result.Contains("edit-loop guard", StringComparison.Ordinal));
        Assert.False(activity.EndedForEditLoop);
        Assert.Equal(9, model.Requests);
    }

    [Fact]
    public async Task A_call_that_is_not_from_the_runner_is_untouched()
    {
        StepToolActivity activity = Watched();

        (List<string> results, _) = await RunAsync(activity, runner: false, Failing, EditThenRun(4, "node --test test/limits.test.ts"));

        Assert.DoesNotContain(results, result => result.Contains("edit-loop guard", StringComparison.Ordinal));
        Assert.False(activity.EndedForEditLoop);
    }
}
