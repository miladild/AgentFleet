
namespace AgentFleet;

/// <summary>Which machine, if any, runs the sandbox container.</summary>
internal enum SandboxMode
{
    /// <summary>No sandbox tool is offered.</summary>
    Off,

    /// <summary>Docker on the hub itself.</summary>
    Local,

    /// <summary>Docker on another machine, reached over SSH.</summary>
    Ssh
}

/// <summary>
/// Where and how the sandbox tool runs. Nothing here assumes a particular network: with no
/// configuration at all the sandbox uses the hub's own Docker when it is installed and is
/// switched off otherwise. Values come from the "sandbox" section of fleet.config.json,
/// then the SANDBOX_* environment variables.
/// </summary>
internal sealed class DockerSandboxOptions
{
    private DockerSandboxOptions(SandboxMode mode, string summary, SandboxSshTarget ssh, TimeSpan executionTimeout)
    {
        Mode = mode;
        Summary = summary;
        Ssh = ssh;
        ExecutionTimeout = executionTimeout;
    }

    /// <summary>Off, a local Docker on this machine, or Docker on an SSH machine.</summary>
    public SandboxMode Mode { get; }

    /// <summary>One line for the startup log: what was chosen and why.</summary>
    public string Summary { get; }

    /// <summary>The ssh machine's settings; empty unless the mode is ssh.</summary>
    public SandboxSshTarget Ssh { get; }

    /// <summary>The host name or address of the SSH machine.</summary>
    public string Host => Ssh.Host;

    /// <summary>The SSH port of the sandbox machine.</summary>
    public int Port => Ssh.Port;

    /// <summary>The account the sandbox commands run as over SSH.</summary>
    public string User => Ssh.User;

    /// <summary>The private key file used to log in to the SSH machine.</summary>
    public string KeyPath => Ssh.KeyPath;

    /// <summary>Whether the SSH commands run through sudo.</summary>
    public bool UseSudo => Ssh.UseSudo;

    /// <summary>The longest a sandbox run may take before it is stopped.</summary>
    public TimeSpan ExecutionTimeout { get; }

    /// <summary>The ssh machine's remembered host key fingerprint; null accepts any (see FleetSandboxConfig.HostKey).</summary>
    public string? HostKey => Ssh.HostKey;

    /// <summary>
    /// Chooses the sandbox mode and its settings from the config file and the SANDBOX_* variables. In auto mode an SSH
    /// host wins, then a local Docker, and otherwise the sandbox is switched off. Invalid values throw, so a bad
    /// setting stops startup.
    /// </summary>
    /// <param name="config">The sandbox section of fleet.config.json, or null when the file has none.</param>
    /// <param name="configuration">The source of the SANDBOX_* environment variables.</param>
    /// <param name="dockerOnPath">Seam for tests; defaults to looking for a docker executable on PATH.</param>
    public static DockerSandboxOptions Resolve(
        FleetSandboxConfig? config,
        IConfiguration configuration,
        Func<bool>? dockerOnPath = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        string? requested = Clean(config?.Mode) ?? Clean(configuration["SANDBOX_MODE"]);
        requested = requested?.ToLowerInvariant();
        if (requested is not (null or "auto" or "off" or "local" or "ssh"))
        {
            throw new InvalidOperationException(
                $"Sandbox mode '{requested}' is not valid - use off, local, ssh or leave it out for auto.");
        }

        string? host = Clean(config?.Host) ?? Clean(configuration["SANDBOX_SSH_HOST"]);
        TimeSpan timeout = ResolveTimeout(config, configuration);

        (SandboxMode? chosen, string reason) = ChooseMode(requested, host, dockerOnPath);
        if (chosen is not { } mode)
        {
            return Off(reason, timeout);
        }

        if (mode == SandboxMode.Local)
        {
            return new DockerSandboxOptions(mode, $"local Docker ({reason})", SandboxSshTarget.NotUsed, timeout);
        }

        if (host is null)
        {
            throw new InvalidOperationException(
                "The sandbox is set to ssh but has no host. Set sandbox.host in fleet.config.json (or SANDBOX_SSH_HOST).");
        }

        (int port, string user, string keyPath, bool useSudo) = ResolveSshSettings(config, configuration);
        var target = new SandboxSshTarget(host, port, user, keyPath, useSudo, Clean(config?.HostKey));
        return new DockerSandboxOptions(mode, $"Docker over ssh to {user}@{host}:{port} ({reason})", target, timeout);
    }

    // Picks the mode from the requested setting and the configured host. A null mode means the sandbox is switched off, for the reason returned.
    private static (SandboxMode? Mode, string Reason) ChooseMode(string? requested, string? host, Func<bool>? dockerOnPath)
    {
        switch (requested)
        {
            case "off":
                return (null, "sandbox is switched off in the configuration");
            case "local":
                return (SandboxMode.Local, "configured as local");
            case "ssh":
                return (SandboxMode.Ssh, "configured as ssh");
            default:
                if (host is not null)
                {
                    return (SandboxMode.Ssh, "an ssh host is configured");
                }

                if ((dockerOnPath ?? DockerIsOnPath)())
                {
                    return (SandboxMode.Local, "Docker was found on this machine");
                }

                return (null, "no ssh host is configured and Docker was not found on this machine");
        }
    }

    // The port, user, key file and sudo flag for the ssh sandbox. The key file must exist.
    private static (int Port, string User, string KeyPath, bool UseSudo) ResolveSshSettings(FleetSandboxConfig? config, IConfiguration configuration)
    {
        int port = config?.Port ?? ParsePort(configuration["SANDBOX_SSH_PORT"]);
        if (port is < 1 or > 65535)
        {
            throw new InvalidOperationException("The sandbox ssh port must be between 1 and 65535.");
        }

        string user = Clean(config?.User) ?? Clean(configuration["SANDBOX_SSH_USER"]) ?? Environment.UserName;

        string keyPath = Clean(config?.KeyPath) ?? Clean(configuration["SANDBOX_SSH_KEY_PATH"]) ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".ssh",
            "id_ed25519");
        if (!File.Exists(keyPath))
        {
            throw new InvalidOperationException(
                $"The sandbox ssh key does not exist: {keyPath}. Set sandbox.keyPath in fleet.config.json (or SANDBOX_SSH_KEY_PATH).");
        }

        bool useSudo = config?.Sudo ?? bool.TryParse(configuration["SANDBOX_SSH_SUDO"], out bool parsed) && parsed;

        return (port, user, keyPath, useSudo);
    }

    private static DockerSandboxOptions Off(string reason, TimeSpan timeout) =>
        new(SandboxMode.Off, $"off ({reason})", SandboxSshTarget.NotUsed, timeout);

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static int ParsePort(string? value) =>
        value is null ? 22 : int.TryParse(value, out int port) ? port : 0;

    private static TimeSpan ResolveTimeout(FleetSandboxConfig? config, IConfiguration configuration)
    {
        int seconds = config?.TimeoutSeconds ??
            (int.TryParse(configuration["SANDBOX_EXECUTION_TIMEOUT_SECONDS"], out int fromEnvironment) ? fromEnvironment : 20);
        if (seconds is < 1 or > 120)
        {
            throw new InvalidOperationException("The sandbox execution timeout must be between 1 and 120 seconds.");
        }

        return TimeSpan.FromSeconds(seconds);
    }

    private static bool DockerIsOnPath()
    {
        string[] names = OperatingSystem.IsWindows() ? ["docker.exe", "docker.cmd"] : ["docker"];
        string? path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path))
        {
            return false;
        }

        foreach (string directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (string name in names)
            {
                try
                {
                    if (File.Exists(Path.Combine(directory.Trim('"'), name)))
                    {
                        return true;
                    }
                }
                catch (ArgumentException)
                {
                    // A malformed PATH entry is not a reason to fail startup.
                }
            }
        }

        return false;
    }
}
