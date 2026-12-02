namespace AgentFleet;

/// <summary>
/// The sandbox the tool uses right now. Saving new sandbox settings in the web UI swaps it, so they apply
/// to the next call without a restart; a call already running keeps the executor it started with.
/// </summary>
internal sealed class SandboxHolder
{
    private readonly ILogger _logger;
    private volatile Current _current;

    /// <summary>Starts with the sandbox the settings describe and logs which one was chosen.</summary>
    public SandboxHolder(DockerSandboxOptions options, ILogger logger)
    {
        _logger = logger;
        _current = Build(options);
        _logger.LogInformation("Sandbox: {Summary}.", options.Summary);
    }

    /// <summary>The settings the current sandbox was built from.</summary>
    public DockerSandboxOptions Options => _current.Options;

    /// <summary>Null while the sandbox is switched off; the tool is then not offered.</summary>
    public DockerSandboxExecutor? Executor => _current.Executor;

    /// <summary>Replaces the sandbox with one built from new settings. A call already running keeps the executor it started with.</summary>
    public void Apply(DockerSandboxOptions options)
    {
        _current = Build(options);
        _logger.LogInformation("Sandbox changed from the web UI: {Summary}.", options.Summary);
    }

    private Current Build(DockerSandboxOptions options) =>
        new(options, options.Mode == SandboxMode.Off ? null : new DockerSandboxExecutor(options, _logger));

    private sealed record Current(DockerSandboxOptions Options, DockerSandboxExecutor? Executor);
}
