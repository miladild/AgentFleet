namespace AgentFleet.Tests;

public sealed partial class EditCheckGateTests : IDisposable
{
    [Fact]
    public async Task A_failed_check_that_names_no_test_keeps_the_edit_and_says_so()
    {
        var files = SeededFiles();
        EditCheckGate gate = NewGate(files, new ScriptedCheck(Failing(3), "Exit code: 1\n--- stdout ---\nsomething odd happened").RunAsync);

        string reply = await Write(gate, files, Path3, "v1");

        Assert.Equal("v1", files.Text(Path3));
        Assert.Equal("Wrote src/shop.ts\n[Check after this edit: no failing test named, best so far 3. The edit is kept and not counted.]", reply);
        EditCheckSummary summary = await gate.FinishAsync(CancellationToken.None);
        Assert.Equal(0, summary.Counts.Refused);
        Assert.Equal(0, summary.Counts.Restored);
    }

    [Fact]
    public async Task A_check_that_did_not_run_disables_the_gate_and_the_reply_is_unchanged()
    {
        var files = SeededFiles();
        var check = new ScriptedCheck("Error: the command was refused by the command policy");
        EditCheckGate gate = NewGate(files, check.RunAsync);

        string reply = await Write(gate, files, Path3, "v1");
        string again = await Write(gate, files, Path3, "v2");

        Assert.Equal("Wrote src/shop.ts", reply);
        Assert.Equal("Wrote src/shop.ts", again);
        Assert.Equal(1, check.Calls);
        EditCheckSummary summary = await gate.FinishAsync(CancellationToken.None);
        Assert.True(summary.Switch.Disabled);
        Assert.Contains("did not run", summary.Switch.DisabledReason);
    }

    [Fact]
    public async Task A_baseline_slower_than_the_maximum_disables_the_gate()
    {
        var files = new MemoryFiles();
        var settings = new EditCheckSettings { MaximumCheckTime = TimeSpan.FromMilliseconds(50) };
        var check = new ScriptedCheck(Failing(3));
        EditCheckGate gate = NewGate(files, async ct =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(120), ct);
            return await check.RunAsync(ct);
        }, settings);

        string reply = await Write(gate, files, Path3, "v1");

        Assert.Equal("Wrote src/shop.ts", reply);
        EditCheckSummary summary = await gate.FinishAsync(CancellationToken.None);
        Assert.True(summary.Switch.Disabled);
        Assert.Contains("longer", summary.Switch.DisabledReason);
    }

    [Fact]
    public async Task A_check_slower_than_three_times_the_maximum_after_an_edit_disables_the_gate()
    {
        var files = new MemoryFiles();
        var settings = new EditCheckSettings { MaximumCheckTime = TimeSpan.FromMilliseconds(50) };
        int calls = 0;
        EditCheckGate gate = NewGate(files, async ct =>
        {
            calls++;
            if (calls == 1) return Failing(3);
            await Task.Delay(Timeout.Infinite, ct);
            return Failing(3);
        }, settings);

        string reply = await Write(gate, files, Path3, "v1");

        Assert.Equal("Wrote src/shop.ts", reply);
        Assert.Equal("v1", files.Text(Path3));
        EditCheckSummary summary = await gate.FinishAsync(CancellationToken.None);
        Assert.True(summary.Switch.Disabled);
    }

    [Fact]
    public async Task A_check_that_throws_disables_the_gate_and_the_reply_is_unchanged()
    {
        var files = SeededFiles();
        EditCheckGate gate = NewGate(files, _ => throw new InvalidOperationException("boom"));

        string reply = await Write(gate, files, Path3, "v1");

        Assert.Equal("Wrote src/shop.ts", reply);
        EditCheckSummary summary = await gate.FinishAsync(CancellationToken.None);
        Assert.True(summary.Switch.Disabled);
    }

    [Fact]
    public async Task Disabling_the_gate_makes_it_inert_for_the_rest_of_the_attempt()
    {
        var files = SeededFiles();
        var check = new ScriptedCheck(Failing(3), DoesNotLoad);
        EditCheckGate gate = NewGate(files, check.RunAsync);

        gate.Disable("a file was moved or deleted");
        string reply = await Write(gate, files, Path3, "broken");

        Assert.Equal("Wrote src/shop.ts", reply);
        Assert.Equal("broken", files.Text(Path3));
        Assert.Equal(0, check.Calls);
        EditCheckSummary summary = await gate.FinishAsync(CancellationToken.None);
        Assert.Equal("a file was moved or deleted", summary.Switch.DisabledReason);
    }

    [Fact]
    public async Task A_switched_off_gate_runs_no_check_and_changes_nothing()
    {
        var files = SeededFiles();
        var check = new ScriptedCheck(Failing(3), DoesNotLoad);
        EditCheckGate gate = NewGate(files, check.RunAsync, new EditCheckSettings { Enabled = false });

        string reply = await Write(gate, files, Path3, "broken");

        Assert.Equal("Wrote src/shop.ts", reply);
        Assert.Equal("broken", files.Text(Path3));
        Assert.Equal(0, check.Calls);
        EditCheckSummary summary = await gate.FinishAsync(CancellationToken.None);
        Assert.True(summary.Switch.Disabled);
        Assert.False(gate.StopRequested);
    }

    [Fact]
    public async Task A_later_check_without_the_exit_code_disables_the_gate_and_keeps_the_edit()
    {
        var files = SeededFiles();
        var check = new ScriptedCheck(Failing(3), "refused by policy: the command is not allowed");
        EditCheckGate gate = NewGate(files, check.RunAsync);

        string reply = await Write(gate, files, Path3, "v1");

        Assert.Equal("Wrote src/shop.ts", reply);
        Assert.Equal("v1", files.Text(Path3));
        Assert.Equal(2, check.Calls);

        string following = await Write(gate, files, Path3, "v2");

        Assert.Equal("Wrote src/shop.ts", following);
        Assert.Equal("v2", files.Text(Path3));
        Assert.Equal(2, check.Calls);
        EditCheckSummary summary = await gate.FinishAsync(CancellationToken.None);
        Assert.True(summary.Switch.Disabled);
        Assert.Equal("the check did not run: its output does not start with the exit code", summary.Switch.DisabledReason);
    }
}
