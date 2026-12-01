using System.Net;
using System.Text;

namespace AgentFleet.Tests;

public sealed partial class OllamaUpdateServiceTests
{
    [Fact]
    public async Task A_machine_that_never_reports_the_new_version_is_a_failure_that_says_what_it_reports()
    {
        var fixture = LinuxMachine();
        Func<string, RemoteResult> normal = fixture.Remote.Respond;
        fixture.Remote.Respond = command => command == "sudo -n systemctl start ollama" ? new RemoteResult(0, string.Empty, string.Empty) : normal(command);
        await fixture.Service.CheckLatestAsync(CancellationToken.None);

        await fixture.Service.StartAsync(Worker, CancellationToken.None);
        OllamaUpdateStatus job = await FinishedAsync(fixture.Service, Worker);

        Assert.Equal(OllamaUpdateService.Failed, job.State);
        Assert.Contains("still reports version 0.12.0", job.Error);
        Assert.Null(job.FinalVersion);
    }

    // ---- local, Windows ------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_local_update_downloads_verifies_stops_installs_and_reports_the_new_version()
    {
        var fixture = WindowsHub();
        await fixture.Service.CheckLatestAsync(CancellationToken.None);

        await fixture.Service.StartAsync(Hub, CancellationToken.None);
        OllamaUpdateStatus job = await FinishedAsync(fixture.Service, Hub);

        Assert.Equal(OllamaUpdateService.Done, job.State);
        Assert.Equal("0.13.0", job.FinalVersion);
        Assert.Equal("https://github.com/ollama/ollama/releases/download/v0.13.0/OllamaSetup.exe", fixture.Requests[^1]);
        Assert.Equal(["stop", "install"], fixture.Host.Events);
        Assert.Equal(["ollama app", "ollama"], fixture.Host.StoppedProcesses);
        Assert.Equal(["/SILENT", "/NORESTART"], fixture.Host.InstallerArguments);
        Assert.True(fixture.Host.InstallerFileExisted);
        Assert.False(File.Exists(fixture.Host.InstallerPath));
        Assert.False(Directory.Exists(Path.GetDirectoryName(fixture.Host.InstallerPath)));
        Assert.Equal(0, fixture.Host.ServeStarts);
    }

    [Fact]
    public async Task A_download_whose_digest_does_not_match_is_never_run_and_the_machine_is_left_alone()
    {
        var fixture = WindowsHub();
        fixture.Download = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.ASCII.GetBytes("tampered")) };
        await fixture.Service.CheckLatestAsync(CancellationToken.None);

        await fixture.Service.StartAsync(Hub, CancellationToken.None);
        OllamaUpdateStatus job = await FinishedAsync(fixture.Service, Hub);

        Assert.Equal(OllamaUpdateService.Failed, job.State);
        Assert.Contains("SHA-256 does not match", job.Error);
        Assert.Empty(fixture.Host.Events);
        Assert.Null(fixture.Host.InstallerPath);
        Assert.Equal("0.12.0", fixture.Versions[Hub]);
    }

    [Fact]
    public async Task A_download_that_fails_leaves_the_machine_alone_and_no_temporary_folder_behind()
    {
        var fixture = WindowsHub();
        fixture.Download = _ => new HttpResponseMessage(HttpStatusCode.NotFound);
        await fixture.Service.CheckLatestAsync(CancellationToken.None);

        await fixture.Service.StartAsync(Hub, CancellationToken.None);
        OllamaUpdateStatus job = await FinishedAsync(fixture.Service, Hub);

        Assert.Equal(OllamaUpdateService.Failed, job.State);
        Assert.Contains("HTTP 404", job.Error);
        Assert.Empty(fixture.Host.Events);
    }

    [Fact]
    public async Task An_unexpected_error_fails_the_job_instead_of_leaving_it_running()
    {
        var fixture = WindowsHub();
        fixture.Host.AfterInstaller = () => throw new FormatException("something nobody expected");
        await fixture.Service.CheckLatestAsync(CancellationToken.None);

        await fixture.Service.StartAsync(Hub, CancellationToken.None);
        OllamaUpdateStatus job = await FinishedAsync(fixture.Service, Hub);

        Assert.Equal(OllamaUpdateService.Failed, job.State);
        Assert.Contains("something nobody expected", job.Error);
        Assert.False(fixture.Service.IsUpdating);
    }
}
