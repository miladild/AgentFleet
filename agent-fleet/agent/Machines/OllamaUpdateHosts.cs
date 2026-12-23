using System.ComponentModel;
using System.Diagnostics;
using System.Net.Sockets;
using System.Text.Json;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace AgentFleet;

/// <summary>Why an update did not happen, in words for the person who clicked. <see cref="Status"/> is the HTTP answer a request gets.</summary>
internal sealed class OllamaUpdateException(string message, int status = StatusCodes.Status409Conflict) : Exception(message)
{
    /// <summary>The HTTP status the request receives: 409 Conflict unless the thrower gives another.</summary>
    public int Status { get; } = status;
}

/// <summary>Asks one Ollama server which version it runs. Null when it does not answer.</summary>
internal interface IOllamaVersionProbe
{
    /// <summary>Returns the version the server reports, or null when it does not answer.</summary>
    Task<string?> GetVersionAsync(Uri root, CancellationToken cancellationToken);
}

/// <summary>Reads a server's version over HTTP, with the shared fleet health client and a five-second limit.</summary>
internal sealed class HttpOllamaVersionProbe(IHttpClientFactory clients) : IOllamaVersionProbe
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    /// <summary>Asks the server for its version, giving up after five seconds.</summary>
    public Task<string?> GetVersionAsync(Uri root, CancellationToken cancellationToken) =>
        OllamaApi.VersionAsync(clients.CreateClient(FleetHealthMonitor.HttpClientName), root, Timeout, cancellationToken);
}

/// <summary>What the update of the machine this backend runs on needs from the operating system. Faked in tests.</summary>
internal interface IOllamaHostActions
{
    /// <summary>True when the backend runs on Windows.</summary>
    bool IsWindows { get; }

    /// <summary>True when the backend is a Windows service: its account is not the person's, so an installer would put Ollama in the wrong profile.</summary>
    bool IsWindowsService { get; }

    /// <summary>Where ollama.exe is installed, or null when it is not found.</summary>
    string? OllamaExecutable();

    /// <summary>Ends every process with one of these names, and its children.</summary>
    void StopProcesses(IReadOnlyList<string> names);

    /// <summary>Runs the installer and waits for it. Its exit code, or -1 when it did not finish in time (it is ended then).</summary>
    Task<int> RunInstallerAsync(string installerPath, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken);

    /// <summary>Starts "ollama serve" without a window, and does not wait for it.</summary>
    void StartServeHidden(string executable);
}

/// <summary>The Windows version of the host actions: the per-user Ollama install, the local process list and the Windows service check.</summary>
internal sealed class WindowsOllamaHost : IOllamaHostActions
{
    /// <summary>True when the backend runs on Windows.</summary>
    public bool IsWindows => OperatingSystem.IsWindows();

    /// <summary>True when the backend runs as a Windows service.</summary>
    public bool IsWindowsService => OperatingSystem.IsWindows() &&
        Microsoft.Extensions.Hosting.WindowsServices.WindowsServiceHelpers.IsWindowsService();

    /// <summary>Finds ollama.exe in the per-user install folder, or returns null when it is not there.</summary>
    public string? OllamaExecutable()
    {
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Ollama", "ollama.exe");
        return File.Exists(path) ? path : null;
    }

    /// <summary>Ends the named processes and their children, waiting up to ten seconds for each one to exit.</summary>
    public void StopProcesses(IReadOnlyList<string> names)
    {
        foreach (string name in names)
        {
            foreach (Process process in Process.GetProcessesByName(name))
            {
                using (process)
                {
                    try
                    {
                        ProcessTools.KillTree(process);
                        process.WaitForExit(10_000);
                    }
                    catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or NotSupportedException)
                    {
                        // It ended by itself in the meantime.
                    }
                }
            }
        }
    }

    /// <summary>Starts the installer and waits for it, ending its process tree when the time runs out.</summary>
    public async Task<int> RunInstallerAsync(string installerPath, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken)
    {
        // The installer's output is not redirected: it relaunches Ollama's app, which must not be tied to a pipe this process owns.
        var start = new ProcessStartInfo(installerPath, arguments) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(installerPath)! };
        using Process process = Process.Start(start) ?? throw new OllamaUpdateException("The installer could not be started.");
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(limit.Token);
            return process.ExitCode;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            ProcessTools.KillTree(process);
            return -1;
        }
    }

    /// <summary>Starts "ollama serve" with no window and does not wait for it.</summary>
    public void StartServeHidden(string executable)
    {
        var start = new ProcessStartInfo(executable, ["serve"])
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = Path.GetDirectoryName(executable)!
        };
        Process.Start(start)?.Dispose();
    }
}

/// <summary>The exit code, and the trimmed output and error text, of one remote command.</summary>
internal sealed record RemoteResult(int ExitCode, string Output, string Error);

/// <summary>One SSH sign-in that runs one command after another.</summary>
internal interface IRemoteShell : IDisposable
{
    /// <summary>Runs one command and returns its result. An exit code of -1 means it did not finish within the timeout.</summary>
    Task<RemoteResult> RunAsync(string command, TimeSpan timeout, CancellationToken cancellationToken);
}

/// <summary>Opens a remote shell to a machine from its update settings.</summary>
internal interface IRemoteShellFactory
{
    /// <summary>Signs in to the configured machine and returns a shell for it.</summary>
    Task<IRemoteShell> OpenAsync(FleetOllamaUpdateConfig config, CancellationToken cancellationToken);
}

/// <summary>
/// SSH with the update account's key, to a machine whose host key is pinned. This account is not the worker workspace
/// account: that one is checked to have no administrator rights, this one has narrow, named sudo rights.
/// </summary>
internal sealed class SshRemoteShellFactory : IRemoteShellFactory
{
    /// <summary>Signs in over SSH with the configured key, user and pinned host key. Throws when the key file is missing or sign-in fails.</summary>
    public async Task<IRemoteShell> OpenAsync(FleetOllamaUpdateConfig config, CancellationToken cancellationToken)
    {
        string keyPath = Environment.ExpandEnvironmentVariables((config.KeyPath ?? string.Empty).Trim());
        if (!Path.IsPathRooted(keyPath))
        {
            keyPath = Path.GetFullPath(keyPath);
        }

        if (!File.Exists(keyPath))
        {
            throw new OllamaUpdateException("The SSH key configured for updating this machine was not found on this computer.");
        }

        SshClient? client = null;
        try
        {
            // When no address answers, the name is kept, so the sign-in fails with its own reason.
            string name = config.Host!.Trim();
            string host = (await MachineConnector.Shared.FirstAnsweringAddressAsync(name, config.Port, cancellationToken))?.ToString() ?? name;
            client = new SshClient(host, config.Port, config.User!.Trim(), new PrivateKeyFile(keyPath));
            client.ConnectionInfo.Timeout = TimeSpan.FromSeconds(15);
            client.KeepAliveInterval = TimeSpan.FromSeconds(30);
            SshHostKey.Guard(client, config.HostKey, null);
            await client.ConnectAsync(cancellationToken);
            return new Shell(client);
        }
        catch (Exception exception) when (exception is SshException or SocketException or IOException)
        {
            client?.Dispose();
            throw new OllamaUpdateException(
                $"Could not sign in over SSH to {config.Host}: {exception.Message} (check the address, the key, and that the pinned host key is the machine's).",
                StatusCodes.Status502BadGateway);
        }
    }

    private sealed class Shell(SshClient client) : IRemoteShell
    {
        public async Task<RemoteResult> RunAsync(string command, TimeSpan timeout, CancellationToken cancellationToken)
        {
            using SshCommand running = client.CreateCommand(command);
            running.CommandTimeout = timeout;
            try
            {
                await running.ExecuteAsync(cancellationToken);
            }
            catch (SshOperationTimeoutException)
            {
                return new RemoteResult(-1, string.Empty, $"It did not finish within {timeout.TotalSeconds:0} seconds.");
            }

            return new RemoteResult(running.ExitStatus ?? -1, running.Result.Trim(), running.Error.Trim());
        }

        public void Dispose() => client.Dispose();
    }
}
