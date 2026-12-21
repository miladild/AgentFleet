namespace AgentFleet.Tests;

// A sync judges a worker output's size by what the folder listing reported, and still refuses one over the limit.
public sealed class WorkerWorkspaceSyncSizeTests
{
    [Fact]
    public void An_output_at_the_limit_is_accepted()
    {
        Assert.Null(Record.Exception(() => WorkerHubSync.RefuseOversizedWorkerFile("out.bin", 20 * 1024 * 1024)));
    }

    [Fact]
    public void An_output_over_the_limit_is_refused_by_name()
    {
        IOException refused = Assert.Throws<IOException>(() => WorkerHubSync.RefuseOversizedWorkerFile("out.bin", (20 * 1024 * 1024) + 1));
        Assert.Contains("out.bin", refused.Message);
    }
}
