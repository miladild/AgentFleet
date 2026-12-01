using Microsoft.AspNetCore.Http;

namespace AgentFleet.Tests;

public sealed partial class OllamaUpdateServiceTests
{
    [Fact]
    public async Task An_older_machine_with_a_method_can_be_updated_once_the_release_is_checked()
    {
        var fixture = LinuxMachine();
        await fixture.Service.CheckLatestAsync(CancellationToken.None);

        OllamaMachineStatus machine = Assert.Single((await fixture.Service.ListAsync(CancellationToken.None)).Machines);

        Assert.True(machine.CanUpdate);
        Assert.Null(machine.BlockedReason);
        Assert.Equal("ssh-linux", machine.UpdateMethod);
        Assert.Equal("linux", machine.Platform);
        Assert.Empty(machine.ManualSteps);
    }

    [Fact]
    public async Task A_machine_without_a_method_gets_the_manual_steps_for_its_platform_instead()
    {
        var fixture = new OllamaUpdateFixture();
        fixture.UseNodes(OllamaUpdateFixture.Node("worker", "http://192.0.2.10:11434/v1", platform: "windows"));
        fixture.Versions[Worker] = "0.12.0";
        await fixture.Service.CheckLatestAsync(CancellationToken.None);

        OllamaMachineStatus machine = Assert.Single((await fixture.Service.ListAsync(CancellationToken.None)).Machines);
        OllamaManualStep step = Assert.Single(machine.ManualSteps);

        Assert.False(machine.CanUpdate);
        Assert.Contains("No update method", machine.BlockedReason);
        Assert.Equal("windows", step.Platform);
        Assert.Equal("https://github.com/ollama/ollama/releases/download/v0.13.0/OllamaSetup.exe", step.Url);
        Assert.Equal(OllamaUpdateFixture.InstallerSha, step.Sha256);
        Assert.Equal([".\\OllamaSetup.exe /SILENT /NORESTART"], step.Commands);
    }

    [Fact]
    public async Task The_local_method_is_only_for_the_machine_the_fleet_runs_on_and_only_on_Windows()
    {
        var elsewhere = new OllamaUpdateFixture();
        elsewhere.UseNodes(OllamaUpdateFixture.Node("worker", "http://192.0.2.10:11434/v1", OllamaUpdateFixture.Method("local")));
        elsewhere.Versions[Worker] = "0.12.0";
        await elsewhere.Service.CheckLatestAsync(CancellationToken.None);
        Assert.Contains("only works for the machine the fleet runs on", Assert.Single((await elsewhere.Service.ListAsync(CancellationToken.None)).Machines).BlockedReason);

        var notWindows = WindowsHub();
        notWindows.Host.IsWindows = false;
        await notWindows.Service.CheckLatestAsync(CancellationToken.None);
        Assert.Contains("Windows only", Assert.Single((await notWindows.Service.ListAsync(CancellationToken.None)).Machines).BlockedReason);

        var service = WindowsHub();
        service.Host.IsWindowsService = true;
        await service.Service.CheckLatestAsync(CancellationToken.None);
        Assert.Contains("Windows service", Assert.Single((await service.Service.ListAsync(CancellationToken.None)).Machines).BlockedReason);
    }

    // ---- Refusals ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task An_update_before_the_check_is_refused()
    {
        var fixture = LinuxMachine();

        OllamaUpdateException refused = await RefusedAsync(() => fixture.Service.StartAsync(Worker, CancellationToken.None));

        Assert.Equal(StatusCodes.Status409Conflict, refused.Status);
        Assert.Contains("Check for updates first", refused.Message);
        Assert.Equal(0, fixture.Remote.Opened);
    }
}
