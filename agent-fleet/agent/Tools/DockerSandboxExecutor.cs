namespace AgentFleet;

/// <summary>
/// Runs untrusted, model-generated code in a throwaway Docker container, either on this machine or on another one
/// reached over SSH (see DockerSandboxOptions). The container is the safety boundary (non-root, read-only root
/// filesystem, capabilities dropped, resource-limited, ephemeral), not an approval gate, so the model's code runs
/// without a prompt.
/// </summary>
internal sealed partial class DockerSandboxExecutor
{
    private static readonly IReadOnlyDictionary<string, (string Image, string Interpreter)> Runtimes =
        new Dictionary<string, (string Image, string Interpreter)>(StringComparer.OrdinalIgnoreCase)
        {
            ["python"] = ("python:3.12-slim", "python3 -"),
            ["bash"] = ("python:3.12-slim", "bash -s"),
            ["javascript"] = ("node:22-slim", "node -"),
            ["node"] = ("node:22-slim", "node -"),
        };

    private readonly DockerSandboxOptions _options;
    private readonly ILogger _logger;

    /// <summary>Creates an executor for a sandbox that is switched on. A sandbox that is off has nothing to run code on, so it is refused.</summary>
    public DockerSandboxExecutor(DockerSandboxOptions options, ILogger logger)
    {
        if (options.Mode == SandboxMode.Off)
        {
            throw new ArgumentException("A sandbox that is switched off has no executor.", nameof(options));
        }

        _options = options;
        _logger = logger;
    }

    /// <summary>
    /// Runs the code in a fresh container and returns what it printed. The language picks the image and the
    /// interpreter; the code is piped to that interpreter's input and never put on the command line.
    /// </summary>
    public async Task<SandboxExecutionResult> ExecuteAsync(
        string language,
        string code,
        CancellationToken cancellationToken)
    {
        if (!Runtimes.TryGetValue(language.Trim(), out (string Image, string Interpreter) runtime))
        {
            string supported = string.Join(", ", Runtimes.Keys.Distinct(StringComparer.OrdinalIgnoreCase));
            return new SandboxExecutionResult(false, string.Empty, null, false,
                $"Unsupported language '{language}'. Supported: {supported}.");
        }

        string containerName = $"fleet-sandbox-{Guid.NewGuid():N}";

        // Fixed argument list: user-provided code is never interpolated into this
        // command line, only piped to the interpreter's stdin. That, not escaping, is
        // what rules out shell/command injection here - the shell (local or remote) only
        // ever sees this exact literal string, regardless of code content.
        List<string> dockerArguments =
        [
            "run", "--rm", "-i",
            "--name", containerName,
            "--network", "bridge",
            "--memory=512m",
            "--cpus=1",
            "--pids-limit=128",
            "--cap-drop=ALL",
            "--security-opt=no-new-privileges",
            "--read-only",
            "--tmpfs", "/tmp:rw,size=64m",
            "--user", "1000:1000",
            "--workdir", "/tmp",
            runtime.Image,
            .. runtime.Interpreter.Split(' ')
        ];

        return _options.Mode == SandboxMode.Local
            ? await ExecuteLocalAsync(dockerArguments, containerName, code, cancellationToken)
            : await ExecuteOverSshAsync(dockerArguments, containerName, code, cancellationToken);
    }
}
