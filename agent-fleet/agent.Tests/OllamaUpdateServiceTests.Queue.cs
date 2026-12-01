using Microsoft.AspNetCore.Http;

namespace AgentFleet.Tests;

public sealed partial class OllamaUpdateServiceTests
{
    [Fact]
    public async Task A_second_update_while_one_runs_is_refused()
    {
        var fixture = WindowsHub();
        var release = new TaskCompletionSource();
        fixture.Host.BeforeInstallerFinishes = () => release.Task;
        await fixture.Service.CheckLatestAsync(CancellationToken.None);

        await fixture.Service.StartAsync(Hub, CancellationToken.None);
        await WaitUntilAsync(() => fixture.Host.InstallerPath is not null);
        OllamaUpdateException refused = await RefusedAsync(() => fixture.Service.StartAsync(Hub, CancellationToken.None));
        OllamaMachineStatus machine = Assert.Single((await fixture.Service.ListAsync(CancellationToken.None)).Machines);

        Assert.Equal(StatusCodes.Status409Conflict, refused.Status);
        Assert.Contains("already running", refused.Message);
        Assert.False(machine.CanUpdate);
        Assert.True((await fixture.Service.ListAsync(CancellationToken.None)).UpdateRunning);
        Assert.Equal(OllamaUpdateService.Running, Assert.Single(fixture.Service.List()).State);

        release.SetResult();
        Assert.Equal(OllamaUpdateService.Done, (await FinishedAsync(fixture.Service, Hub)).State);
    }

    [Fact]
    public async Task Update_all_goes_through_the_machines_one_at_a_time_and_skips_the_ones_that_need_nothing()
    {
        var fixture = new OllamaUpdateFixture();
        fixture.UseNodes(
            OllamaUpdateFixture.Node("one", "http://192.0.2.10:11434/v1", OllamaUpdateFixture.Ssh()),
            OllamaUpdateFixture.Node("two", "http://192.0.2.11:11434/v1", OllamaUpdateFixture.Ssh() with { Host = "192.0.2.11" }),
            OllamaUpdateFixture.Node("current", "http://192.0.2.12:11434/v1", OllamaUpdateFixture.Ssh() with { Host = "192.0.2.12" }),
            OllamaUpdateFixture.Node("manual", "http://192.0.2.13:11434/v1"));
        fixture.Versions[Worker] = "0.12.0";
        fixture.Versions[Second] = "0.11.5";
        fixture.Versions["http://192.0.2.12:11434/"] = "0.13.0";
        fixture.Versions["http://192.0.2.13:11434/"] = "0.10.0";
        fixture.Remote.Respond = LinuxRemote("/home/fleet-updater", () =>
        {
            fixture.Versions[Worker] = OllamaUpdateFixture.Latest;
            fixture.Versions[Second] = OllamaUpdateFixture.Latest;
        });
        await fixture.Service.CheckLatestAsync(CancellationToken.None);

        IReadOnlyList<OllamaUpdateStatus> started = await fixture.Service.StartAsync(null, CancellationToken.None);
        await FinishedAsync(fixture.Service, Worker);

        Assert.Equal([Worker, Second], started.Select(job => job.Url));
        Assert.Equal([OllamaUpdateService.Done, OllamaUpdateService.Done], fixture.Service.List().Select(job => job.State));
        Assert.Equal(2, fixture.Remote.Opened);
        Assert.Equal(1, fixture.Remote.MostAtOnce);
        Assert.Equal(2, fixture.Remote.Commands.Count(command => command == "sudo -n systemctl stop ollama"));
    }

    [Fact]
    public async Task A_plan_that_starts_between_machines_stops_the_rest_of_the_run()
    {
        var fixture = new OllamaUpdateFixture();
        fixture.UseNodes(
            OllamaUpdateFixture.Node("one", "http://192.0.2.10:11434/v1", OllamaUpdateFixture.Ssh()),
            OllamaUpdateFixture.Node("two", "http://192.0.2.11:11434/v1", OllamaUpdateFixture.Ssh() with { Host = "192.0.2.11" }));
        fixture.Versions[Worker] = "0.12.0";
        fixture.Versions[Second] = "0.12.0";
        fixture.Remote.Respond = LinuxRemote("/home/fleet-updater", () =>
        {
            fixture.Versions[Worker] = OllamaUpdateFixture.Latest;
            fixture.PlanRunning = true;
        });
        await fixture.Service.CheckLatestAsync(CancellationToken.None);

        await fixture.Service.StartAsync(null, CancellationToken.None);
        await FinishedAsync(fixture.Service, Worker);

        IReadOnlyList<OllamaUpdateStatus> jobs = fixture.Service.List();
        Assert.Equal(OllamaUpdateService.Done, jobs.Single(job => job.Url == Worker).State);
        OllamaUpdateStatus skipped = jobs.Single(job => job.Url == Second);
        Assert.Equal(OllamaUpdateService.Failed, skipped.State);
        Assert.Contains("plan started", skipped.Error);
        Assert.Equal(1, fixture.Remote.Opened);
    }

    [Fact]
    public async Task A_finished_update_raises_the_finished_event_once_per_machine()
    {
        var fixture = LinuxMachine();
        var finished = new List<OllamaUpdateStatus>();
        fixture.Service.Finished += finished.Add;
        await fixture.Service.CheckLatestAsync(CancellationToken.None);

        await fixture.Service.StartAsync(Worker, CancellationToken.None);
        await FinishedAsync(fixture.Service, Worker);

        OllamaUpdateStatus only = Assert.Single(finished);
        Assert.Equal(OllamaUpdateService.Done, only.State);
    }
}
