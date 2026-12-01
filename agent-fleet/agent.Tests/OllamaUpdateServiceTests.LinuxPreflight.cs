
namespace AgentFleet.Tests;

public sealed partial class OllamaUpdateServiceTests
{
    [Theory]
    [InlineData("sudo -n true", "cannot use sudo")]
    [InlineData("command -v curl", "curl is not installed")]
    [InlineData("command -v zstd", "zstd is not installed")]
    public async Task A_missing_requirement_is_reported_before_anything_is_downloaded(string failing, string expected)
    {
        var fixture = LinuxMachine();
        Func<string, RemoteResult> normal = fixture.Remote.Respond;
        fixture.Remote.Respond = command => command == failing ? new RemoteResult(1, string.Empty, string.Empty) : normal(command);
        await fixture.Service.CheckLatestAsync(CancellationToken.None);

        await fixture.Service.StartAsync(Worker, CancellationToken.None);
        OllamaUpdateStatus job = await FinishedAsync(fixture.Service, Worker);

        Assert.Equal(OllamaUpdateService.Failed, job.State);
        Assert.Contains(expected, job.Error);
        Assert.DoesNotContain(fixture.Remote.Commands, command => command.StartsWith("curl", StringComparison.Ordinal) || command.Contains("systemctl"));
    }

    [Theory]
    [InlineData("relative/home")]
    [InlineData("/home/a b")]
    [InlineData("/home/x;id")]
    [InlineData("/home/x/../../etc")]
    [InlineData("")]
    public async Task A_home_folder_with_odd_characters_is_refused_so_nothing_odd_enters_a_command(string home)
    {
        var fixture = LinuxMachine();
        fixture.Remote.Respond = command => command.StartsWith("printf", StringComparison.Ordinal)
            ? new RemoteResult(0, home, string.Empty)
            : new RemoteResult(0, string.Empty, string.Empty);
        await fixture.Service.CheckLatestAsync(CancellationToken.None);

        await fixture.Service.StartAsync(Worker, CancellationToken.None);
        OllamaUpdateStatus job = await FinishedAsync(fixture.Service, Worker);

        Assert.Equal(OllamaUpdateService.Failed, job.State);
        Assert.DoesNotContain(fixture.Remote.Commands, command => command.StartsWith("mkdir", StringComparison.Ordinal) || command.StartsWith("curl", StringComparison.Ordinal));
    }
}
