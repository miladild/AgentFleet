
namespace AgentFleet.Tests;

public sealed partial class OllamaUpdateServiceTests
{
    [Fact]
    public async Task An_installer_that_fails_is_reported_and_ollama_is_started_when_nothing_answers()
    {
        var fixture = WindowsHub();
        fixture.Host.InstallerExit = 5;
        fixture.Host.AfterInstaller = () => fixture.Versions[Hub] = null;
        await fixture.Service.CheckLatestAsync(CancellationToken.None);

        await fixture.Service.StartAsync(Hub, CancellationToken.None);
        OllamaUpdateStatus job = await FinishedAsync(fixture.Service, Hub);

        Assert.Equal(OllamaUpdateService.Failed, job.State);
        Assert.Contains("exited with code 5", job.Error);
        Assert.Contains("is not answering", job.Error);
        Assert.Equal(1, fixture.Host.ServeStarts);
        Assert.False(Directory.Exists(Path.GetDirectoryName(fixture.Host.InstallerPath)));
    }

    [Fact]
    public async Task When_the_installer_finishes_but_nothing_answers_the_server_is_started_hidden_and_the_update_can_still_succeed()
    {
        var fixture = WindowsHub();
        fixture.Host.AfterInstaller = () => fixture.Versions[Hub] = null;
        fixture.Host.Probe = root =>
            fixture.Host.ServeStarts > 0 ? OllamaUpdateFixture.Latest : fixture.Versions.GetValueOrDefault(root.AbsoluteUri);
        await fixture.Service.CheckLatestAsync(CancellationToken.None);

        await fixture.Service.StartAsync(Hub, CancellationToken.None);
        OllamaUpdateStatus job = await FinishedAsync(fixture.Service, Hub);

        Assert.Equal(OllamaUpdateService.Done, job.State);
        Assert.Equal(1, fixture.Host.ServeStarts);
    }

    [Fact]
    public async Task A_machine_that_keeps_reporting_the_old_version_after_the_installer_is_a_failure()
    {
        var fixture = WindowsHub();
        fixture.Host.AfterInstaller = null;
        await fixture.Service.CheckLatestAsync(CancellationToken.None);

        await fixture.Service.StartAsync(Hub, CancellationToken.None);
        OllamaUpdateStatus job = await FinishedAsync(fixture.Service, Hub);

        Assert.Equal(OllamaUpdateService.Failed, job.State);
        Assert.Contains("still reports version 0.12.0", job.Error);
        Assert.Equal(0, fixture.Host.ServeStarts);
        Assert.False(Directory.Exists(Path.GetDirectoryName(fixture.Host.InstallerPath)));
    }

    // ---- One at a time ---------------------------------------------------------------------------------------------
}
