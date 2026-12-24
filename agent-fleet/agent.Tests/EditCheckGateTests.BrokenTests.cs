namespace AgentFleet.Tests;

public sealed partial class EditCheckGateTests
{
    // Two old tests pass and three new ones fail before the first edit.
    private const string BeforeTheEdit = "Exit code: 1\n✔ old one (1ms)\n✔ old two (1ms)\n✖ new one (1ms)\n✖ new two (1ms)\n✖ new three (1ms)\nℹ tests 5";
    private const string Traded = "Exit code: 1\n✖ old one (1ms)\n✖ old two (1ms)\n✔ new one (1ms)\n✔ new two (1ms)\n✔ new three (1ms)\nℹ tests 5";

    [Fact]
    public async Task An_edit_that_breaks_old_tests_is_no_improvement_and_the_reply_names_them()
    {
        MemoryFiles files = SeededFiles();
        EditCheckGate gate = NewGate(files, new ScriptedCheck(BeforeTheEdit, Traded).RunAsync);

        string reply = await Write(gate, files, Path3, "v1");

        Assert.StartsWith($"Wrote {Path3}\nThese tests passed before your change and fail now:\n- old one\n- old two\n", reply);
        Assert.EndsWith("[Check after this edit: 2 failing, 2 of them passed before, best so far 3. It did not improve on the best state.]", reply);
        await gate.FinishAsync(CancellationToken.None);
        Assert.Equal("v0", files.Text(Path3));
        Assert.Equal(["old one", "old two"], gate.TestsBefore!.Passing);
    }
}
