namespace AgentFleet.Tests;

public sealed partial class EditCheckGateTests : IDisposable
{
    [Fact]
    public async Task The_hub_path_is_unchanged_when_a_gate_is_pushed_but_no_worker_is_set()
    {
        Directory.CreateDirectory(_directory);
        string path = Path.Combine(_directory, "a.txt");
        var files = new MemoryFiles();
        int calls = 0;
        EditCheckGate gate = NewGate(files, _ =>
        {
            calls++;
            return Task.FromResult(Passing);
        });

        using (EditCheckContext.Push(gate))
        {
            await WorkspaceTools.WriteFileAsync(path, "hello", CancellationToken.None);
            await WorkspaceTools.EditFileAsync(path, "hello", "hello again", null, CancellationToken.None);
        }

        Assert.Equal("hello again", File.ReadAllText(path));
        Assert.Equal(0, calls);
        Assert.False(gate.StopRequested);
    }

    [Fact]
    public void The_gate_context_is_empty_outside_a_push()
    {
        var files = new MemoryFiles();
        EditCheckGate gate = NewGate(files, _ => Task.FromResult(Passing));

        Assert.Null(EditCheckContext.Current);
        using (EditCheckContext.Push(gate))
        {
            Assert.Same(gate, EditCheckContext.Current);
        }

        Assert.Null(EditCheckContext.Current);
    }
}
