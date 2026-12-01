using Microsoft.Extensions.AI;

namespace AgentFleet.Tests;

public sealed partial class FleetFunctionInvokerTests
{
    // A worker's whole-file write to a test file must register its tests (see PlanRunnerToolPolicy.UnregisteredTestFileRefusal).
    private const string ScriptOnlyTest = "const assert = require('node:assert');\nassert.equal(1 + 1, 2);\n";
    private const string RegisteredTest = "test('adds two numbers', () => {\n  assert.equal(1 + 1, 2);\n});\n";

    [Theory]
    [InlineData(null)]
    [InlineData(PlanRunnerToolPolicy.TestWriterRole)]
    public async Task A_worker_whole_file_write_of_a_test_file_that_registers_no_test_is_refused_and_nothing_is_written(string? role)
    {
        var written = new List<string>();
        var tool = AIFunctionFactory.Create((string path, string content) => { written.Add(path); return "Wrote " + path; }, "write_file", "Writes a file.");
        var model = CallOnce("write_file", new Dictionary<string, object?> { ["path"] = "test/add.test.js", ["content"] = ScriptOnlyTest });
        string contextId = NewContextId();

        string[] results = await RunAsync(NewInvoker(), model, tool, runner: true, role: role, contextId: contextId).WaitAsync(SafetyLimit);

        Assert.Empty(written);
        Assert.Contains("test/add.test.js registers no tests", results[0], StringComparison.Ordinal);
        Assert.Contains("test('name', async () => { ... })", results[0], StringComparison.Ordinal);
        Assert.Contains("inside test blocks", results[0], StringComparison.Ordinal);
        Assert.Equal(2, model.Requests); // The round goes on, so the worker can write the file again.
        FleetContextEvent recorded = Assert.Single(Store.AllEvents(contextId), e => e.Kind == FleetContextEventKind.ToolResult);
        Assert.True(ContextText.Bool(recorded.Payload, "isError"));
    }

    [Fact]
    public async Task A_worker_whole_file_write_of_a_test_file_that_registers_its_test_runs()
    {
        var written = new List<string>();
        var tool = AIFunctionFactory.Create((string path, string content) => { written.Add(path); return "Wrote " + path; }, "write_file", "Writes a file.");
        var model = CallOnce("write_file", new Dictionary<string, object?> { ["path"] = "test/add.test.js", ["content"] = RegisteredTest });

        string[] results = await RunAsync(NewInvoker(), model, tool, runner: true).WaitAsync(SafetyLimit);

        Assert.Equal(["test/add.test.js"], written);
        Assert.Equal("Wrote test/add.test.js", results[0]);
    }

    [Fact]
    public async Task A_worker_partial_edit_of_a_test_file_is_not_judged()
    {
        var edited = new List<string>();
        var tool = AIFunctionFactory.Create((string path, string oldText, string newText) => { edited.Add(path); return "Edited " + path; }, "edit_file", "Edits a file.");
        var model = CallOnce("edit_file", new Dictionary<string, object?> { ["path"] = "test/add.test.js", ["oldText"] = "1 + 1", ["newText"] = "2 + 2" });

        string[] results = await RunAsync(NewInvoker(), model, tool, runner: true).WaitAsync(SafetyLimit);

        Assert.Equal(["test/add.test.js"], edited);
        Assert.Equal("Edited test/add.test.js", results[0]);
    }

    [Fact]
    public async Task A_chat_write_of_a_test_file_that_registers_no_test_is_not_judged()
    {
        var written = new List<string>();
        var tool = AIFunctionFactory.Create((string path, string content) => { written.Add(path); return "Wrote " + path; }, "write_file", "Writes a file.");
        var model = CallOnce("write_file", new Dictionary<string, object?> { ["path"] = "test/add.test.js", ["content"] = ScriptOnlyTest });

        string[] results = await RunAsync(NewInvoker(), model, tool, runner: false).WaitAsync(SafetyLimit);

        Assert.Equal(["test/add.test.js"], written);
        Assert.Equal("Wrote test/add.test.js", results[0]);
    }
}
