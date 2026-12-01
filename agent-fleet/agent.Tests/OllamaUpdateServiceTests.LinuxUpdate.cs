
namespace AgentFleet.Tests;

public sealed partial class OllamaUpdateServiceTests
{
    [Fact]
    public async Task The_linux_update_runs_exactly_these_commands_and_reports_the_new_version()
    {
        var fixture = LinuxMachine();
        await fixture.Service.CheckLatestAsync(CancellationToken.None);

        await fixture.Service.StartAsync(Worker, CancellationToken.None);
        OllamaUpdateStatus job = await FinishedAsync(fixture.Service, Worker);

        const string folder = "/home/fleet-updater/.ollama-update";
        const string file = folder + "/ollama-linux-amd64.tar.zst";
        Assert.Equal(
            [
                "sudo -n true",
                "command -v curl",
                "command -v zstd",
                "printf '%s' \"$HOME\"",
                $"mkdir -p -m 700 '{folder}'",
                $"curl -fsSL -o '{file}' 'https://github.com/ollama/ollama/releases/download/v0.13.0/ollama-linux-amd64.tar.zst'",
                $"echo '{OllamaUpdateFixture.LinuxSha}  {file}' | sha256sum -c -",
                "sudo -n systemctl stop ollama",
                "sudo -n rm -rf /usr/lib/ollama",
                $"sudo -n tar -I zstd -xf '{file}' -C /usr",
                "sudo -n systemctl start ollama",
                $"rm -f '{file}'"
            ],
            fixture.Remote.Commands);
        Assert.Equal(OllamaUpdateService.Done, job.State);
        Assert.Equal("0.12.0", job.FromVersion);
        Assert.Equal("0.13.0", job.TargetVersion);
        Assert.Equal("0.13.0", job.FinalVersion);
        Assert.Null(job.Error);
        Assert.Equal(["worker"], job.Nodes);
    }

    [Fact]
    public async Task A_digest_mismatch_on_linux_stops_before_anything_is_stopped_or_replaced()
    {
        var fixture = LinuxMachine();
        Func<string, RemoteResult> normal = fixture.Remote.Respond;
        fixture.Remote.Respond = command => command.Contains("sha256sum -c", StringComparison.Ordinal)
            ? new RemoteResult(1, string.Empty, "ollama-linux-amd64.tar.zst: FAILED")
            : normal(command);
        await fixture.Service.CheckLatestAsync(CancellationToken.None);

        await fixture.Service.StartAsync(Worker, CancellationToken.None);
        OllamaUpdateStatus job = await FinishedAsync(fixture.Service, Worker);

        Assert.Equal(OllamaUpdateService.Failed, job.State);
        Assert.Contains("SHA-256", job.Error);
        Assert.Contains("Nothing on that machine was changed", job.Error);
        Assert.DoesNotContain(fixture.Remote.Commands, command => command.Contains("systemctl") || command.Contains("rm -rf") || command.Contains("tar -I"));
        Assert.StartsWith("rm -f '", fixture.Remote.Commands[^1]);
        Assert.Equal("0.12.0", (await fixture.Service.ListAsync(CancellationToken.None)).Machines.Single().Version);
    }

    [Fact]
    public async Task A_failure_after_the_stop_starts_ollama_again_and_says_exactly_what_failed()
    {
        var fixture = LinuxMachine();
        Func<string, RemoteResult> normal = fixture.Remote.Respond;
        fixture.Remote.Respond = command => command.StartsWith("sudo -n tar", StringComparison.Ordinal)
            ? new RemoteResult(2, string.Empty, "tar: Unexpected EOF in archive")
            : normal(command);
        await fixture.Service.CheckLatestAsync(CancellationToken.None);

        await fixture.Service.StartAsync(Worker, CancellationToken.None);
        OllamaUpdateStatus job = await FinishedAsync(fixture.Service, Worker);

        Assert.Equal(OllamaUpdateService.Failed, job.State);
        Assert.Contains("unpacking the new files", job.Error);
        Assert.Contains("exit 2", job.Error);
        Assert.Contains("Unexpected EOF", job.Error);
        Assert.Contains("started again", job.Error);
        int tar = fixture.Remote.Commands.FindIndex(command => command.StartsWith("sudo -n tar", StringComparison.Ordinal));
        Assert.Equal("sudo -n systemctl start ollama", fixture.Remote.Commands[tar + 1]);
        Assert.StartsWith("rm -f '", fixture.Remote.Commands[^1]);
    }

    [Fact]
    public async Task When_starting_again_also_fails_the_message_says_ollama_may_be_down()
    {
        var fixture = LinuxMachine();
        fixture.Remote.Respond = command => command.StartsWith("printf", StringComparison.Ordinal)
            ? new RemoteResult(0, "/home/fleet-updater", string.Empty)
            : command.StartsWith("sudo -n rm -rf", StringComparison.Ordinal) || command == "sudo -n systemctl start ollama"
                ? new RemoteResult(1, string.Empty, "sudo: a password is required")
                : new RemoteResult(0, string.Empty, string.Empty);
        await fixture.Service.CheckLatestAsync(CancellationToken.None);

        await fixture.Service.StartAsync(Worker, CancellationToken.None);
        OllamaUpdateStatus job = await FinishedAsync(fixture.Service, Worker);

        Assert.Contains("removing the old files", job.Error);
        Assert.Contains("may be stopped", job.Error);
        Assert.Contains("sudo systemctl start ollama", job.Error);
    }
}
