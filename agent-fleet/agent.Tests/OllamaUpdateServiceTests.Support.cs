
namespace AgentFleet.Tests;

public sealed partial class OllamaUpdateServiceTests
{
    private const string Hub = "http://127.0.0.1:11434/";
    private const string Worker = "http://192.0.2.10:11434/";
    private const string Second = "http://192.0.2.11:11434/";

    private static async Task<OllamaUpdateStatus> FinishedAsync(OllamaUpdateService service, string url)
    {
        for (int attempt = 0; attempt < 600; attempt++)
        {
            if (!service.IsUpdating)
            {
                return service.List().Single(job => job.Url == url);
            }

            await Task.Delay(10);
        }

        throw new TimeoutException("The update did not finish.");
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (int attempt = 0; attempt < 600 && !condition(); attempt++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition(), "The condition was not reached in time.");
    }

    private static async Task<OllamaUpdateException> RefusedAsync(Func<Task> action) => await Assert.ThrowsAsync<OllamaUpdateException>(action);

    private static OllamaUpdateFixture LinuxMachine(string installed = "0.12.0")
    {
        var fixture = new OllamaUpdateFixture();
        fixture.UseNodes(OllamaUpdateFixture.Node("worker", "http://192.0.2.10:11434/v1", OllamaUpdateFixture.Ssh()));
        fixture.Versions[Worker] = installed;
        // The start command is what brings the new version up on a real machine.
        fixture.Remote.Respond = LinuxRemote("/home/" + OllamaUpdateFixture.LinuxUser, () =>
        {
            fixture.Versions[Worker] = OllamaUpdateFixture.Latest;
        });
        return fixture;
    }

    private static OllamaUpdateFixture WindowsHub(string installed = "0.12.0")
    {
        var fixture = new OllamaUpdateFixture();
        fixture.Versions[Hub] = installed;
        fixture.Host.AfterInstaller = () => fixture.Versions[Hub] = OllamaUpdateFixture.Latest;
        return fixture;
    }

    // Answers the remote commands of a Linux machine: the home folder lookup, and the start command, which runs onStart.
    private static Func<string, RemoteResult> LinuxRemote(string home, Action onStart) => command =>
    {
        if (command.StartsWith("printf", StringComparison.Ordinal))
        {
            return new RemoteResult(0, home, string.Empty);
        }

        if (command == "sudo -n systemctl start ollama")
        {
            onStart();
        }

        return new RemoteResult(0, string.Empty, string.Empty);
    };

    // ---- Asking GitHub ---------------------------------------------------------------------------------------
}
