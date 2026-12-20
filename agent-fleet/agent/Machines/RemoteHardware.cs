using System.Net;
using System.Net.Sockets;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace AgentFleet;

/// <summary>Why an SSH sign-in for a hardware reading did not work, in words that name no address, account or key.</summary>
internal sealed class WorkspaceShellException(string message) : Exception(message);

/// <summary>Opens a remote shell with a machine's SSH workspace account. Faked in tests.</summary>
internal interface IWorkspaceShellFactory
{
    /// <summary>Signs in with the workspace's key, pinned to its host key. Throws <see cref="WorkspaceShellException"/> when it cannot.</summary>
    Task<IRemoteShell> OpenAsync(FleetWorkerWorkspaceConfig workspace, CancellationToken cancellationToken);
}

/// <summary>
/// Reads a machine's graphics cards and memory over its SSH workspace with a few fixed commands. Nothing a person typed is ever
/// part of a command: the workspace's platform only picks which fixed set runs.
/// </summary>
internal static class RemoteHardware
{
    /// <summary>The graphics card query; the same on Linux and Windows (nvidia-smi is on the path on both with the NVIDIA driver).</summary>
    public const string NvidiaCommand = "nvidia-smi --query-gpu=name,memory.total --format=csv,noheader,nounits";

    /// <summary>Linux memory: the MemTotal line of /proc/meminfo.</summary>
    public const string LinuxMemoryCommand = "grep -m1 MemTotal /proc/meminfo";

    /// <summary>
    /// Windows memory in bytes, from .NET's ComputerInfo (the memory status call, not WMI: a limited account signed in over SSH
    /// is refused WMI). Written without a "$" so it means the same whether the account's SSH shell is cmd or PowerShell.
    /// </summary>
    public const string WindowsMemoryCommand =
        "powershell -NoProfile -NonInteractive -Command \"Add-Type -AssemblyName Microsoft.VisualBasic; (New-Object Microsoft.VisualBasic.Devices.ComputerInfo).TotalPhysicalMemory\"";

    /// <summary>
    /// Windows cards other than NVIDIA: the display driver registry entries, which hold the real memory size (WMI's AdapterRAM
    /// stops at 4 GB). Also written without a "$".
    /// </summary>
    public const string WindowsAdaptersCommand =
        "powershell -NoProfile -NonInteractive -Command \"Get-ItemProperty 'HKLM:\\SYSTEM\\CurrentControlSet\\Control\\Class\\{4d36e968-e325-11ce-bfc1-08002be10318}\\0*' -ErrorAction SilentlyContinue | Select-Object DriverDesc,HardwareInformation.qwMemorySize | ConvertTo-Csv -NoTypeInformation\"";

    /// <summary>Every command a Linux machine may be sent.</summary>
    public static readonly IReadOnlyList<string> LinuxCommands = [NvidiaCommand, LinuxMemoryCommand];

    /// <summary>Every command a Windows machine may be sent.</summary>
    public static readonly IReadOnlyList<string> WindowsCommands = [NvidiaCommand, WindowsMemoryCommand, WindowsAdaptersCommand];

    private static readonly TimeSpan CommandLimit = TimeSpan.FromSeconds(10);

    /// <summary>Runs the fixed commands for the platform on an open shell and reads their answers.</summary>
    public static async Task<MachineHardware> ReadAsync(IRemoteShell shell, string platform, DateTimeOffset now, CancellationToken cancellationToken)
    {
        bool windows = string.Equals(platform, "windows", StringComparison.OrdinalIgnoreCase);
        RemoteResult nvidia = await shell.RunAsync(NvidiaCommand, CommandLimit, cancellationToken);
        IReadOnlyList<GpuCard> cards = nvidia.ExitCode == 0 ? MachineHardwareText.NvidiaCards(nvidia.Output) : [];
        if (cards.Count == 0 && windows)
        {
            RemoteResult adapters = await shell.RunAsync(WindowsAdaptersCommand, CommandLimit, cancellationToken);
            cards = adapters.ExitCode == 0 ? MachineHardwareText.WindowsAdapters(adapters.Output) : [];
        }

        RemoteResult memory = await shell.RunAsync(windows ? WindowsMemoryCommand : LinuxMemoryCommand, CommandLimit, cancellationToken);
        double? ramGb = memory.ExitCode != 0 ? null : windows ? MachineHardwareText.BytesAsGb(memory.Output) : MachineHardwareText.LinuxMemTotalGb(memory.Output);

        string? reason = (cards.Count, ramGb) switch
        {
            (0, null) => "Neither a graphics card nor the memory size could be read.",
            (0, _) => windows ? "No graphics card with its own memory was found." : "No NVIDIA graphics card was found (nvidia-smi gave no card).",
            (_, null) => "The memory size could not be read.",
            _ => null
        };

        return cards.Count == 0 && ramGb is null
            ? MachineHardware.Failed("ssh", reason!, now)
            : MachineHardware.Known("ssh", windows ? "windows" : "linux", cards, ramGb, now, reason);
    }
}

/// <summary>
/// SSH with the workspace account's key, refused unless the machine's host key is pinned and matches. The workspace account
/// is the limited one plan work runs under; only the fixed hardware commands are sent with it here.
/// </summary>
internal sealed class SshWorkspaceShellFactory : IWorkspaceShellFactory
{
    private static readonly TimeSpan ConnectLimit = TimeSpan.FromSeconds(10);

    // How long one address may take to accept before the next is tried (as in MachineConnector).
    private static readonly TimeSpan PerAddressWait = TimeSpan.FromSeconds(2);

    /// <summary>Signs in, or throws <see cref="WorkspaceShellException"/> with a reason that names no address, account or key.</summary>
    public async Task<IRemoteShell> OpenAsync(FleetWorkerWorkspaceConfig workspace, CancellationToken cancellationToken)
    {
        if (!MachineInventory.HasPinnedHostKey(workspace))
        {
            throw new WorkspaceShellException("The SSH workspace has no pinned host key, so it is not contacted.");
        }

        string keyPath = Environment.ExpandEnvironmentVariables(workspace.KeyPath.Trim());
        if (!Path.IsPathRooted(keyPath))
        {
            keyPath = Path.GetFullPath(keyPath);
        }

        if (!File.Exists(keyPath))
        {
            throw new WorkspaceShellException("The SSH key of this machine's workspace was not found on this computer.");
        }

        string? seen = null;
        SshClient? client = null;
        try
        {
            // The host key is pinned, so connecting to the address that answers instead of the name is safe.
            IPAddress address = await FirstAnsweringAddressAsync(workspace.Host.Trim(), workspace.Port, cancellationToken)
                ?? throw new WorkspaceShellException("Could not connect over SSH: no address of the machine accepted a connection.");
            client = new SshClient(address.ToString(), workspace.Port, workspace.User.Trim(), new PrivateKeyFile(keyPath));
            client.ConnectionInfo.Timeout = ConnectLimit;
            SshHostKey.Guard(client, workspace.HostKey, fingerprint => seen = fingerprint);
            await client.ConnectAsync(cancellationToken);
            return new Shell(client);
        }
        catch (Exception exception) when (exception is SshException or SocketException or IOException or InvalidOperationException)
        {
            client?.Dispose();
            throw new WorkspaceShellException(exception switch
            {
                _ when seen is not null && !string.Equals(seen, workspace.HostKey.Trim(), StringComparison.Ordinal) =>
                    "The machine's SSH host key is not the pinned one, so the connection was refused.",
                SshAuthenticationException => "The SSH workspace key was not accepted.",
                SshOperationTimeoutException => $"SSH did not answer within {ConnectLimit.TotalSeconds:0} seconds.",
                _ => "Could not connect over SSH."
            });
        }
    }

    /// <summary>
    /// The first of the machine's addresses that accepts a connection, tried in the order the fleet's HTTP connections use
    /// (IPv4 before IPv6, link-local last): a name can resolve to an IPv6 address first that never answers (seen on a home
    /// network), which would leave the sign-in waiting for its whole time limit.
    /// </summary>
    internal static async Task<IPAddress?> FirstAnsweringAddressAsync(string host, int port, CancellationToken cancellationToken)
    {
        IPAddress[] resolved;
        try
        {
            resolved = IPAddress.TryParse(host, out IPAddress? literal) ? [literal] : await Dns.GetHostAddressesAsync(host, cancellationToken);
        }
        catch (SocketException)
        {
            return null;
        }

        foreach (IPAddress address in MachineConnector.Shared.Order(host, port, resolved))
        {
            using var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            attempt.CancelAfter(PerAddressWait);
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, port), attempt.Token);
                return address;
            }
            catch (Exception exception) when (exception is SocketException || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
            {
                // Try the next address.
            }
        }

        return null;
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
                return new RemoteResult(-1, string.Empty, string.Empty);
            }

            return new RemoteResult(running.ExitStatus ?? -1, running.Result.Trim(), running.Error.Trim());
        }

        public void Dispose() => client.Dispose();
    }
}
