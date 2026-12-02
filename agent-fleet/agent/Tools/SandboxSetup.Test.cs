using Renci.SshNet;
using Renci.SshNet.Common;

namespace AgentFleet;

/// <summary>The sandbox self-test: checks Docker on this computer or over SSH, and which sandbox images are already downloaded.</summary>
internal static partial class SandboxSetup
{
    /// <summary>Checks that Docker answers on this computer and reports its server version, or the reason it does not.</summary>
    public static async Task<SandboxProbe> ProbeLocalDockerAsync(CancellationToken cancellationToken)
    {
        QuickProcess.Result? version = await QuickProcess.RunAsync("docker", ["version", "--format", "{{.Server.Version}}"], TimeSpan.FromSeconds(10), cancellationToken);
        if (version is null)
        {
            return new SandboxProbe(false, "Docker is not installed on this computer.", InstallDockerHint(remote: false));
        }

        if (version.TimedOut)
        {
            return new SandboxProbe(false, "Docker did not answer within 10 seconds.", "If Docker Desktop is starting, wait until it says it is running and check again.");
        }

        if (version.ExitCode != 0 || version.Output.Length == 0)
        {
            (string detail, string? hint) = ExplainDocker(version.Error.Length > 0 ? version.Error : version.Output, remote: false, Environment.UserName);
            return new SandboxProbe(false, detail, hint);
        }

        return new SandboxProbe(true, version.Output, null);
    }

    /// <summary>
    /// Runs the self-test for the given settings: nothing when the sandbox is switched off, the local Docker check when
    /// it runs on this computer, otherwise the SSH sign-in and the Docker check on the remote machine.
    /// </summary>
    public static async Task<SandboxTestResult> TestAsync(DockerSandboxOptions options, CancellationToken cancellationToken)
    {
        if (options.Mode == SandboxMode.Off)
        {
            return new SandboxTestResult(true, [new SandboxTestStep("Sandbox", true, "Switched off: there is nothing to test.")], null, new List<string>());
        }

        if (options.Mode == SandboxMode.Local)
        {
            return await TestLocalDockerAsync(cancellationToken);
        }

        return await TestRemoteAsync(options, cancellationToken);
    }

    private static async Task<SandboxTestResult> TestRemoteAsync(DockerSandboxOptions options, CancellationToken cancellationToken)
    {
        var steps = new List<SandboxTestStep>();
        var missing = new List<string>();
        string? seen = null;
        SshClient client;
        try
        {
            client = SandboxSsh.CreateClient(options, fingerprint => seen = fingerprint);
        }
        catch (Exception exception) when (exception is SshException or IOException or UnauthorizedAccessException)
        {
            steps.Add(new SandboxTestStep("Key", false, $"The key at {options.KeyPath} could not be read: {exception.Message}"));
            return new SandboxTestResult(false, steps, null, missing);
        }

        using (client)
        {
            var progress = new SandboxTestProgress(steps, missing);
            SandboxTestResult? failed = await ConnectForTestAsync(client, options, progress, () => seen, cancellationToken);
            if (failed is not null)
            {
                return failed;
            }

            await CheckRemoteDockerAsync(client, options, steps, missing, cancellationToken);
            client.Disconnect();
        }

        return new SandboxTestResult(steps.All(step => step.Ok), steps, seen, missing);
    }

    // Null when the sign-in worked. Otherwise the result to report, with the failed step added to steps. The host key is read through
    // currentFingerprint because the client only reports it while connecting.
    private static async Task<SandboxTestResult?> ConnectForTestAsync(
        SshClient client,
        DockerSandboxOptions options,
        SandboxTestProgress progress,
        Func<string?> currentFingerprint,
        CancellationToken cancellationToken)
    {
        (List<SandboxTestStep> steps, List<string> missing) = progress;
        try
        {
            await client.ConnectAsync(cancellationToken);
            steps.Add(new SandboxTestStep("Connect", true, $"Signed in to {options.Host} as {options.User} with the key."));
            return null;
        }
        catch (SshConnectionException) when (options.HostKey is not null && currentFingerprint() is { } fingerprint && fingerprint != options.HostKey)
        {
            steps.Add(new SandboxTestStep("Connect", false, SandboxSsh.HostKeyChanged));
            return new SandboxTestResult(false, steps, currentFingerprint(), missing);
        }
        catch (SshAuthenticationException)
        {
            steps.Add(new SandboxTestStep("Connect", false, $"{options.Host} did not accept the fleet's key for {options.User}.",
                "Install the key on that machine (the button below does it with the machine's password once), or check the user name."));
            return new SandboxTestResult(false, steps, currentFingerprint(), missing);
        }
        catch (Exception exception) when (exception is SshException or System.Net.Sockets.SocketException or TimeoutException)
        {
            steps.Add(new SandboxTestStep("Connect", false, ConnectProblem(options.Host, options.Port, exception),
                "Check the address, that the machine is on, and that its SSH server runs (Linux: sudo systemctl status ssh)."));
            return new SandboxTestResult(false, steps, currentFingerprint(), missing);
        }
    }

    // Checks Docker on this computer and which sandbox images it already has.
    private static async Task<SandboxTestResult> TestLocalDockerAsync(CancellationToken cancellationToken)
    {
        var steps = new List<SandboxTestStep>();
        var missing = new List<string>();
        SandboxProbe probe = await ProbeLocalDockerAsync(cancellationToken);
        steps.Add(new SandboxTestStep("Docker on this computer", probe.Ok, probe.Ok ? $"Docker {probe.Detail} is running." : probe.Detail, probe.Hint));
        if (probe.Ok)
        {
            foreach (string image in Images)
            {
                QuickProcess.Result? inspect = await QuickProcess.RunAsync("docker", ["image", "inspect", image, "--format", "{{.Id}}"], TimeSpan.FromSeconds(10), cancellationToken);
                if (inspect is not { ExitCode: 0 })
                {
                    missing.Add(image);
                }
            }
        }

        return new SandboxTestResult(steps.All(step => step.Ok), steps, null, missing);
    }

    // Checks Docker on the remote machine over the signed-in connection, then which sandbox images it already has.
    private static async Task CheckRemoteDockerAsync(SshClient client, DockerSandboxOptions options, List<SandboxTestStep> steps, List<string> missing,
        CancellationToken cancellationToken)
    {
        string docker = options.UseSudo ? "sudo -n docker" : "docker";
        (int exit, string output, string error) = await RunRemoteAsync(client, $"{docker} version --format {{{{.Server.Version}}}}", TimeSpan.FromSeconds(20), cancellationToken);
        if (exit != 0 || output.Length == 0)
        {
            (string detail, string? hint) = ExplainDocker(error.Length > 0 ? error : output, remote: true, options.User);
            steps.Add(new SandboxTestStep("Docker", false, detail, hint));
            return;
        }

        steps.Add(new SandboxTestStep("Docker", true, $"Docker {output} is running on {options.Host}."));
        foreach (string image in Images)
        {
            (int found, _, _) = await RunRemoteAsync(client, $"{docker} image inspect {image} --format {{{{.Id}}}}", TimeSpan.FromSeconds(20), cancellationToken);
            if (found != 0)
            {
                missing.Add(image);
            }
        }
    }
}
