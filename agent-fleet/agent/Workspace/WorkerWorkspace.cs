using System.Text.RegularExpressions;
using Renci.SshNet;

namespace AgentFleet;

/// <summary>
/// An SSH/SFTP session for one plan attempt. Paths exposed to tools are confined to its staged project; shell
/// commands run as the configured worker account, whose OS permissions must be limited to its own workspace.
/// </summary>
internal sealed partial class WorkerWorkspaceSession : IWorkerWorkspaceSession, IEditCheckFiles
{
    private static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", "node_modules", "bin", "obj", ".next", "dist", "build", "out", ".venv", "venv",
        "__pycache__", ".idea", ".vs", "target", "coverage", "vendor", "TestResults", "playwright-report"
    };
    private static readonly HashSet<string> PrivateFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "copilot-instructions.md", "AGENTS.md", "CLAUDE.md", "fleet.config.json",
        ".npmrc", ".pypirc", ".netrc", ".git-credentials", ".gitconfig", "credentials", "secrets",
        "id_rsa", "id_ed25519", "id_ecdsa", "id_dsa", "authorized_keys", "known_hosts"
    };
    private static readonly Regex SecretEnvironmentFile = new(@"^\.env(?:\..*)?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // Windows reserves these names, with or without an extension, trailing dots and spaces ignored.
    private static readonly Regex WindowsDeviceName = new(@"^(con|prn|aux|nul|com[1-9]|lpt[1-9])(\..*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly HashSet<string> PrivateDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ssh", ".aws", ".azure", ".gnupg", ".kube", "secrets", "credentials"
    };
    private static readonly HashSet<string> PrivateExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pem", ".key", ".p12", ".pfx", ".kdbx"
    };
    private readonly FleetWorkerWorkspaceConfig _config;
    private readonly string _hubRoot;
    private readonly ILogger _logger;
    private readonly TimeSpan _commandTimeout;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly HashSet<string> _stagedFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _stepFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _baselineHashes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Action<IReadOnlyDictionary<string, string>>? _onSynced;
    private readonly IWorkerWorkspaceFileAccess? _fileAccess;
    private readonly IReadOnlyList<PlanFrozenTestFile> _frozenFiles;
    private readonly DateTimeOffset? _planStartedUtc;
    private SftpClient? _sftp;
    private SshClient? _ssh;
    private bool _disposed;

    internal WorkerWorkspaceSession(string machine, FleetWorkerWorkspaceConfig config, string hubRoot, ILogger logger, TimeSpan commandTimeout,
        Action<IReadOnlyDictionary<string, string>>? onSynced = null, IWorkerWorkspaceFileAccess? fileAccess = null,
        IReadOnlyList<PlanFrozenTestFile>? frozenFiles = null, DateTimeOffset? planStartedUtc = null)
    {
        _planStartedUtc = planStartedUtc;
        _onSynced = onSynced;
        _fileAccess = fileAccess;
        _frozenFiles = frozenFiles ?? [];
        Machine = machine;
        _config = config;
        _hubRoot = hubRoot;
        _logger = logger;
        _commandTimeout = commandTimeout;
        RemoteRoot = JoinRemote(config.Root.TrimEnd('/'), "agentfleet", "plans", "workspace", SafePart(machine), SafePart("plan"));
    }

    public string Machine { get; }
    public string Platform => _config.Platform;
    public TimeSpan CommandTimeout => _commandTimeout;
    public string RemoteRoot { get; private set; }
    public string HubRoot => _hubRoot;

    // SSH.NET reads a command's output streams, which can stay open after a timeout; a read that waits on them must not hold up the failure.
    private static readonly TimeSpan PartialOutputReadLimit = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long to wait before each new attempt to open a hub file for upload. Measured: a file that existed before and after was
    /// reported as not found for under a second right after the worker's changes were written back to the hub, and the step was parked.
    /// </summary>
    private static readonly TimeSpan[] HubFileOpenPauses = [TimeSpan.FromMilliseconds(250), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3)];
}
