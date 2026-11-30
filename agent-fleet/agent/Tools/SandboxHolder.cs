namespace AgentFleet;

/// <summary>
/// The sandbox the tool uses right now. Saving new sandbox settings in the web UI swaps it, so they apply
/// to the next call without a restart; a call already running keeps the executor it started with.
/// </summary>
internal sealed class SandboxHolder
{
    private readonly ILogger _logger;
    private volatile Current _current;

    public SandboxHolder(DockerSandboxOptions options, ILogger logger)
    {
        _logger = logger;
        _current = Build(options);
        _logger.LogInformation("Sandbox: {Summary}.", options.Summary);
    }

    public DockerSandboxOptions Options => _current.Options;

    /// <summary>Null while the sandbox is switched off; the tool is then not offered.</summary>
    public DockerSandboxExecutor? Executor => _current.Executor;

    public void Apply(DockerSandboxOptions options)
    {
        _current = Build(options);
        _logger.LogInformation("Sandbox changed from the web UI: {Summary}.", options.Summary);
    }

    private Current Build(DockerSandboxOptions options) =>
        new(options, options.Mode == SandboxMode.Off ? null : new DockerSandboxExecutor(options, _logger));

    private sealed record Current(DockerSandboxOptions Options, DockerSandboxExecutor? Executor);
}
