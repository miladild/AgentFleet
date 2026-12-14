using Microsoft.AspNetCore.Http;

namespace AgentFleet.Tests;

public sealed partial class OllamaUpdateServiceTests
{
    [Fact]
    public async Task A_running_or_approved_plan_gives_a_409_and_nothing_is_touched()
    {
        var fixture = LinuxMachine();
        await fixture.Service.CheckLatestAsync(CancellationToken.None);
        fixture.PlanRunning = true;

        OllamaUpdateException refused = await RefusedAsync(() => fixture.Service.StartAsync(Worker, CancellationToken.None));
        OllamaUpdateException all = await RefusedAsync(() => fixture.Service.StartAsync(null, CancellationToken.None));
        OllamaMachineStatus machine = Assert.Single((await fixture.Service.ListAsync(CancellationToken.None)).Machines);

        Assert.Equal(StatusCodes.Status409Conflict, refused.Status);
        Assert.Equal(StatusCodes.Status409Conflict, all.Status);
        Assert.Contains("plan is running", refused.Message);
        Assert.False(machine.CanUpdate);
        Assert.Equal(0, fixture.Remote.Opened);
        Assert.Empty(fixture.Service.List());
    }

    [Fact]
    public async Task A_model_lab_job_or_fit_measurement_that_runs_gives_a_409_that_names_it_and_nothing_is_touched()
    {
        var fixture = LinuxMachine();
        await fixture.Service.CheckLatestAsync(CancellationToken.None);
        fixture.OtherLongJob = "A model comparison";

        OllamaUpdateException refused = await RefusedAsync(() => fixture.Service.StartAsync(Worker, CancellationToken.None));

        Assert.Equal(StatusCodes.Status409Conflict, refused.Status);
        Assert.StartsWith("A model comparison is running.", refused.Message, StringComparison.Ordinal);
        Assert.Equal(0, fixture.Remote.Opened);
        Assert.Empty(fixture.Service.List());
        Assert.False(fixture.Service.IsUpdating);
    }

    [Fact]
    public async Task An_address_that_is_not_a_fleet_machine_or_not_an_address_is_a_400()
    {
        var fixture = LinuxMachine();
        await fixture.Service.CheckLatestAsync(CancellationToken.None);

        OllamaUpdateException stranger = await RefusedAsync(() => fixture.Service.StartAsync("http://203.0.113.9:11434", CancellationToken.None));
        OllamaUpdateException nonsense = await RefusedAsync(() => fixture.Service.StartAsync("ftp://x", CancellationToken.None));

        Assert.Equal(StatusCodes.Status400BadRequest, stranger.Status);
        Assert.Equal(StatusCodes.Status400BadRequest, nonsense.Status);
        Assert.Equal(0, fixture.Remote.Opened);
    }

    [Fact]
    public async Task A_file_without_a_digest_or_missing_from_the_release_is_refused_before_anything_is_opened_or_downloaded()
    {
        var noDigest = LinuxMachine();
        noDigest.ReleaseJson = OllamaUpdateFixture.Release("0.13.0", linuxDigest: "none");
        await noDigest.Service.CheckLatestAsync(CancellationToken.None);
        OllamaUpdateException refused = await RefusedAsync(() => noDigest.Service.StartAsync(Worker, CancellationToken.None));
        Assert.Contains("no SHA-256", refused.Message);
        Assert.Equal(0, noDigest.Remote.Opened);

        var noFile = LinuxMachine();
        noFile.ReleaseJson = OllamaUpdateFixture.Release("0.13.0", linuxAsset: false);
        await noFile.Service.CheckLatestAsync(CancellationToken.None);
        await RefusedAsync(() => noFile.Service.StartAsync(Worker, CancellationToken.None));
        Assert.Equal(0, noFile.Remote.Opened);

        var windows = WindowsHub();
        windows.ReleaseJson = OllamaUpdateFixture.Release("0.13.0", windowsDigest: "none");
        await windows.Service.CheckLatestAsync(CancellationToken.None);
        await RefusedAsync(() => windows.Service.StartAsync(Hub, CancellationToken.None));
        Assert.Single(windows.Requests);
        Assert.Empty(windows.Host.Events);
    }

    // ---- ssh-linux ---------------------------------------------------------------------------------------------
}
