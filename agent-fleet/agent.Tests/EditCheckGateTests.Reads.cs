namespace AgentFleet.Tests;

public sealed partial class EditCheckGateTests : IDisposable
{
    [Fact]
    public async Task A_refused_path_is_not_tracked_and_the_gate_stays_on_for_a_normal_edit()
    {
        var files = SeededFiles();
        files.ReadOutcomes["tests/limit.ts"] = new Queue<Exception?>([new WorkerPathRefusedException("a frozen test file")]);
        var check = new ScriptedCheck(Failing(3), Failing(2));
        EditCheckGate gate = NewGate(files, check.RunAsync);

        // The file tool refuses this edit itself, so no write follows the look before.
        await gate.BeforeMutationAsync("tests/limit.ts", CancellationToken.None);
        string reply = await Write(gate, files, Path3, "v1");

        Assert.Equal("Wrote src/shop.ts\n[Check after this edit: 2 failing, best so far 2. This is the best state so far.]", reply);
        Assert.Equal(2, check.Calls);
        EditCheckSummary summary = await gate.FinishAsync(CancellationToken.None);
        Assert.False(summary.Switch.Disabled);
    }

    [Fact]
    public async Task A_refused_read_after_an_edit_is_not_tracked_and_the_gate_stays_on()
    {
        var files = SeededFiles();
        files.ReadOutcomes[Path3] = new Queue<Exception?>([null, new WorkerPathRefusedException("a frozen test file")]);
        var check = new ScriptedCheck(Failing(3), Failing(2));
        EditCheckGate gate = NewGate(files, check.RunAsync);

        string reply = await Write(gate, files, Path3, "v1");
        Assert.Equal("Wrote src/shop.ts", reply);
        string next = await Write(gate, files, Path3, "v2");

        Assert.Equal("Wrote src/shop.ts\n[Check after this edit: 2 failing, best so far 2. This is the best state so far.]", next);
        EditCheckSummary summary = await gate.FinishAsync(CancellationToken.None);
        Assert.False(summary.Switch.Disabled);
    }

    [Fact]
    public async Task Any_other_read_failure_still_switches_the_gate_off()
    {
        var files = SeededFiles();
        files.ReadOutcomes[Path3] = new Queue<Exception?>([new IOException("the worker's disk is gone")]);
        var check = new ScriptedCheck(Failing(3), Failing(2));
        EditCheckGate gate = NewGate(files, check.RunAsync);

        string reply = await Write(gate, files, Path3, "v1");

        Assert.Equal("Wrote src/shop.ts", reply);
        EditCheckSummary summary = await gate.FinishAsync(CancellationToken.None);
        Assert.True(summary.Switch.Disabled);
        Assert.Contains("could not read", summary.Switch.DisabledReason);
    }
}
