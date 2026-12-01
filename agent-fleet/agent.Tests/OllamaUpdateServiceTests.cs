using Microsoft.AspNetCore.Http;
using System.Net;

namespace AgentFleet.Tests;

public sealed partial class OllamaUpdateServiceTests
{
    [Fact]
    public async Task Nothing_asks_GitHub_until_the_check_is_clicked()
    {
        var fixture = LinuxMachine();

        OllamaVersionsReport before = await fixture.Service.ListAsync(CancellationToken.None);

        Assert.Empty(fixture.Requests);
        Assert.Null(before.Latest);
        OllamaMachineStatus machine = Assert.Single(before.Machines);
        Assert.Equal("0.12.0", machine.Version);
        Assert.False(machine.CanUpdate);
        Assert.Equal("Check for updates first.", machine.BlockedReason);
    }

    [Fact]
    public async Task The_check_asks_for_the_latest_release_only_with_a_generic_agent_and_no_credentials()
    {
        var fixture = LinuxMachine();

        OllamaReleaseInfo info = await fixture.Service.CheckLatestAsync(CancellationToken.None);

        (string url, string agent, bool authorization) = Assert.Single(fixture.Seen);
        Assert.Equal("https://api.github.com/repos/ollama/ollama/releases/latest", url);
        Assert.StartsWith("agent-fleet/", agent);
        Assert.False(authorization);
        Assert.Equal("0.13.0", info.Version);
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 10, 0, 0, TimeSpan.Zero), info.PublishedAtUtc);
        Assert.Equal(["OllamaSetup.exe", "ollama-linux-amd64.tar.zst", "Ollama-darwin.zip"], info.Assets.Select(asset => asset.Name));
        Assert.Equal(OllamaUpdateFixture.LinuxSha, info.Assets.Single(asset => asset.Name == "ollama-linux-amd64.tar.zst").Sha256);

        OllamaVersionsReport after = await fixture.Service.ListAsync(CancellationToken.None);
        Assert.Equal("0.13.0", after.Latest!.Version);
        Assert.Equal(info.CheckedAtUtc, after.Latest.CheckedAtUtc);
        Assert.Single(fixture.Requests);
    }

    [Fact]
    public async Task A_pre_release_answer_from_GitHub_is_not_kept()
    {
        var fixture = LinuxMachine();
        fixture.ReleaseJson = OllamaUpdateFixture.Release("v0.14.0-rc1", prerelease: true);

        OllamaUpdateException refused = await RefusedAsync(() => fixture.Service.CheckLatestAsync(CancellationToken.None));

        Assert.Equal(StatusCodes.Status502BadGateway, refused.Status);
        Assert.Null((await fixture.Service.ListAsync(CancellationToken.None)).Latest);
    }

    [Fact]
    public async Task An_oversized_answer_from_GitHub_is_refused_unread()
    {
        var fixture = LinuxMachine();
        fixture.ReleaseJson = new string('x', 3 * 1024 * 1024);

        OllamaUpdateException refused = await RefusedAsync(() => fixture.Service.CheckLatestAsync(CancellationToken.None));

        Assert.Equal(StatusCodes.Status502BadGateway, refused.Status);
        Assert.Null((await fixture.Service.ListAsync(CancellationToken.None)).Latest);
    }

    [Fact]
    public async Task A_rate_limited_answer_from_GitHub_is_reported_and_nothing_is_kept()
    {
        var fixture = LinuxMachine();
        fixture.ReleaseStatus = HttpStatusCode.Forbidden;

        OllamaUpdateException refused = await RefusedAsync(() => fixture.Service.CheckLatestAsync(CancellationToken.None));

        Assert.Equal(StatusCodes.Status502BadGateway, refused.Status);
        Assert.Contains("HTTP 403", refused.Message);
        Assert.Null((await fixture.Service.ListAsync(CancellationToken.None)).Latest);
    }

    // ---- What is shown --------------------------------------------------------------------------------------

    [Fact]
    public async Task Nodes_that_share_an_address_are_listed_once_and_each_address_is_asked_once()
    {
        var fixture = new OllamaUpdateFixture();
        fixture.UseNodes(
            OllamaUpdateFixture.Node("worker", "http://192.0.2.10:11434/v1"),
            OllamaUpdateFixture.Node("eyes", "http://192.0.2.10:11434", vision: true),
            OllamaUpdateFixture.Node("small", "192.0.2.11"),
            OllamaUpdateFixture.Node("sleeper", "http://192.0.2.12:11434/v1", vision: true, visionMode: "off"));
        int asked = 0;
        fixture.Host.Probe = _ =>
        {
            Interlocked.Increment(ref asked);
            return "0.12.0";
        };

        OllamaVersionsReport report = await fixture.Service.ListAsync(CancellationToken.None);

        Assert.Equal([Worker, Second], report.Machines.Select(machine => machine.Url));
        Assert.Equal(["worker", "eyes"], report.Machines[0].Nodes);
        Assert.Equal(["small"], report.Machines[1].Nodes);
        Assert.Equal(2, asked);
    }

    [Fact]
    public async Task A_machine_that_does_not_answer_is_listed_without_a_version_and_cannot_be_updated()
    {
        var fixture = LinuxMachine();
        fixture.Versions[Worker] = null;
        await fixture.Service.CheckLatestAsync(CancellationToken.None);

        OllamaMachineStatus machine = Assert.Single((await fixture.Service.ListAsync(CancellationToken.None)).Machines);

        Assert.False(machine.Answers);
        Assert.Null(machine.Version);
        Assert.False(machine.CanUpdate);
        Assert.Contains("does not answer", machine.BlockedReason);
    }

    [Theory]
    [InlineData("0.13.0")]
    [InlineData("0.13.1")]
    [InlineData("0.14.0")]
    public async Task A_machine_at_or_above_the_latest_version_is_never_offered_an_update(string installed)
    {
        var fixture = LinuxMachine(installed);
        await fixture.Service.CheckLatestAsync(CancellationToken.None);

        OllamaMachineStatus machine = Assert.Single((await fixture.Service.ListAsync(CancellationToken.None)).Machines);
        OllamaUpdateException refused = await RefusedAsync(() => fixture.Service.StartAsync(Worker, CancellationToken.None));

        Assert.True(machine.UpToDate);
        Assert.False(machine.CanUpdate);
        Assert.Empty(machine.ManualSteps);
        Assert.Equal("Already up to date.", refused.Message);
        Assert.Equal(0, fixture.Remote.Opened);
    }
}
