namespace AgentFleet;

/// <summary>
/// Where the run_sandboxed_code tool runs its throwaway Docker container. Every field is
/// optional; the SANDBOX_* environment variables fill in what the file leaves out.
/// </summary>
/// <param name="Mode">
/// "off" (no sandbox tool), "local" (Docker on the hub itself) or "ssh" (Docker on another
/// machine, reached over SSH with a key). Missing means auto: ssh if a host is given,
/// otherwise local if Docker is installed, otherwise off.
/// </param>
/// <param name="Sudo">Prefix the remote docker command with sudo (ssh mode, when the account is not in the docker group).</param>
/// <param name="HostKey">
/// The ssh machine's host key fingerprint ("SHA256:..."), remembered when the sandbox is tested and saved in
/// the web UI. When set, a machine answering with a different key is refused. Missing means any key is accepted.
/// </param>
internal sealed record FleetSandboxConfig(
    string? Mode = null,
    string? Host = null,
    int? Port = null,
    string? User = null,
    string? KeyPath = null,
    bool? Sudo = null,
    int? TimeoutSeconds = null,
    string? HostKey = null);
