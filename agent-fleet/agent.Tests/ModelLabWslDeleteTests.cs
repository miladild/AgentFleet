namespace AgentFleet.Tests;

public sealed class ModelLabWslDeleteTests
{
    [Theory]
    [InlineData("/home/tester/fleet-modellab/envs/2026.12.9", true)]
    [InlineData("/home/tester/fleet-modellab/jobs/abc", true)]
    [InlineData("/home/tester/fleet-modellab", false)]
    [InlineData("/home/tester/fleet-modellab/", false)]
    [InlineData("/home/tester/fleet-modellab/../other", false)]
    [InlineData("/home/tester/fleet-modellab/./", false)]
    [InlineData("/home/tester/other/envs", false)]
    [InlineData("fleet-modellab/envs", false)]
    [InlineData("/", false)]
    public void Only_paths_below_the_lab_folder_may_be_deleted(string path, bool allowed) =>
        Assert.Equal(allowed, SystemLabWslFiles.IsInsideLabHome(path));
}
