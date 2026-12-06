namespace AgentFleet.Tests;

public sealed partial class WorkerWorkspaceTests
{
    [Theory]
    [InlineData("src/app.js", true)]
    [InlineData("data/alerts.json", true)]
    public void An_ordinary_project_path_may_be_staged_and_synced(string relative, bool expected)
    {
        Assert.Equal(expected, WorkerWorkspaceSession.IsAllowedProjectFile(relative));
    }

    [Theory]
    [InlineData(@"C:\temp\alerts-test-1.json")]
    [InlineData("src/a:b.json")]
    public void A_worker_file_named_like_a_windows_path_is_left_on_the_worker_when_the_hub_is_windows(string relative)
    {
        // Such a name cannot be a project path on a Windows hub, so it is neither staged against nor synced back. On another hub
        // it is an ordinary file name and stays allowed.
        Assert.Equal(!OperatingSystem.IsWindows(), WorkerWorkspaceSession.IsAllowedProjectFile(relative));
    }
}
