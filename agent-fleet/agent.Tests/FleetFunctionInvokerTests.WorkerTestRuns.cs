using Microsoft.Extensions.AI;

namespace AgentFleet.Tests;

public sealed partial class FleetFunctionInvokerTests
{
    // A worker's plain node test command runs with a per-test limit (see WorkerTestCommands.WorkerTestCommand). The tool receives that
    // command, and the attempt's counter logs the same one.
    [Theory]
    [InlineData("node --test test/a.test.js", "node --test --test-force-exit --test-timeout=30000 test/a.test.js")]
    [InlineData("node --test --test-force-exit test/a.test.js", "node --test --test-timeout=30000 --test-force-exit test/a.test.js")]
    [InlineData("node --test test/a.test.js && echo done", "node --test --test-force-exit --test-timeout=30000 test/a.test.js && echo done")]
    public async Task A_workers_node_test_command_runs_with_the_per_test_limit_and_the_attempt_logs_that_command(string requested, string expected)
    {
        var invoker = NewInvoker();
        var activity = new StepToolActivity();
        var logged = new List<(string Tool, string? Command)>();
        activity.Observed = (tool, text) => logged.Add((tool, text));
        var ran = new List<string>();
        var tool = AIFunctionFactory.Create((string command) => { ran.Add(command); return "ok"; }, "run_command", "Runs a command.");
        var model = CallOnce("run_command", new Dictionary<string, object?> { ["command"] = requested });

        await RunAsync(invoker, model, tool, runner: true, activity: activity).WaitAsync(SafetyLimit);

        Assert.Equal([expected], ran);
        Assert.Equal(("run_command", expected), Assert.Single(logged));
    }

    // A node test command that sets its own per-test limit but not the force-exit flag keeps its text and gains the preload that names
    // what is left open after its tests. The attempt's counter logs the command as the worker wrote it.
    [Fact]
    public async Task A_workers_node_test_command_without_the_force_exit_flag_runs_with_the_preload_and_is_logged_as_written()
    {
        const string written = "node --test --test-timeout=5000 test/a.test.js";
        var invoker = NewInvoker();
        var activity = new StepToolActivity();
        var logged = new List<(string Tool, string? Command)>();
        activity.Observed = (tool, text) => logged.Add((tool, text));
        var ran = new List<string>();
        var tool = AIFunctionFactory.Create((string command) => { ran.Add(command); return "ok"; }, "run_command", "Runs a command.");
        var model = CallOnce("run_command", new Dictionary<string, object?> { ["command"] = written });

        await RunAsync(invoker, model, tool, runner: true, activity: activity).WaitAsync(SafetyLimit);

        Assert.Equal([$"node {OpenHandlePreload.Argument()} --test --test-timeout=5000 test/a.test.js"], ran);
        Assert.Equal(("run_command", written), Assert.Single(logged));
    }

    // A worker's test run whose forced exit crashed on Windows (node exits while a connection still closes) runs once more as the
    // worker wrote it, and that second result is the one the worker gets.
    [Fact]
    public async Task A_workers_test_run_whose_forced_exit_crashed_runs_once_more_as_the_worker_wrote_it()
    {
        var invoker = NewInvoker();
        var ran = new List<string>();
        string[] outputs =
        [
            "Exit code: 1\n--- stderr ---\nAssertion failed: !(handle->flags & UV_HANDLE_CLOSING), file src\\win\\async.c, line 94",
            "Exit code: 0\n--- stdout ---\nok"
        ];
        var tool = AIFunctionFactory.Create((string command) => { ran.Add(command); return outputs[ran.Count - 1]; }, "run_command", "Runs a command.");
        var model = CallOnce("run_command", new Dictionary<string, object?> { ["command"] = "node --test test/a.test.js" });

        string[] results = await RunAsync(invoker, model, tool, runner: true).WaitAsync(SafetyLimit);

        Assert.Equal(["node --test --test-force-exit --test-timeout=30000 test/a.test.js", $"node {OpenHandlePreload.Argument()} --test test/a.test.js"], ran);
        Assert.Equal([outputs[1]], results);
    }

    [Fact]
    public async Task A_workers_test_run_that_fails_without_the_crash_is_not_run_again()
    {
        var invoker = NewInvoker();
        var ran = new List<string>();
        const string failure = "Exit code: 1\n--- stdout ---\nAssertionError [ERR_ASSERTION]: expected 1 to equal 2";
        var tool = AIFunctionFactory.Create((string command) => { ran.Add(command); return failure; }, "run_command", "Runs a command.");
        var model = CallOnce("run_command", new Dictionary<string, object?> { ["command"] = "node --test test/a.test.js" });

        string[] results = await RunAsync(invoker, model, tool, runner: true).WaitAsync(SafetyLimit);

        Assert.Equal(["node --test --test-force-exit --test-timeout=30000 test/a.test.js"], ran);
        Assert.Equal([failure], results);
    }

    [Fact]
    public async Task A_chat_test_run_that_crashes_is_not_run_again()
    {
        var invoker = NewInvoker();
        var ran = new List<string>();
        const string crashed = "Exit code: 1\n--- stderr ---\nAssertion failed: !(handle->flags & UV_HANDLE_CLOSING), file src\\win\\async.c, line 94";
        var tool = AIFunctionFactory.Create((string command) => { ran.Add(command); return crashed; }, "run_command", "Runs a command.");
        var model = CallOnce("run_command", new Dictionary<string, object?> { ["command"] = "node --test test/a.test.js" });

        string[] results = await RunAsync(invoker, model, tool, runner: false).WaitAsync(SafetyLimit);

        Assert.Equal(["node --test test/a.test.js"], ran);
        Assert.Equal([crashed], results);
    }
}
