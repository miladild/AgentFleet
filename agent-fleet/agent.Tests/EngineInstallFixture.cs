using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

/// <summary>An install service with a fake machine behind it: no process, no connection and no download is real.</summary>
internal sealed class EngineInstallFixture
{
    public const string Worker = "worker";

    private static readonly FleetWorkerWorkspaceConfig Workspace =
        new("192.0.2.10", "fleet-worker", "C:/keys/worker", "SHA256:AAAA", "/srv/workspaces", "linux");

    public EngineInstallFixture()
    {
        Service = new EngineInstallService(
            () => Config,
            new EngineInstallSeams(Shells, DownloadAsync, new NoOllama(), _ => false, () => PlanRunning(), () => OtherJob, uri => uri.IsLoopback, Clock),
            NullLogger.Instance);
    }

    public FakeShells Shells { get; } = new();

    public ManualClock Clock { get; } = new();

    public Func<bool> PlanRunning { get; set; } = () => false;

    public string? OtherJob { get; set; }

    public Func<EngineFile, CancellationToken, Task> OnDownload { get; set; } = (_, _) => Task.CompletedTask;

    public List<string> Downloaded { get; } = [];

    public FleetConfig Config { get; set; } = With(Node());

    public EngineInstallService Service { get; }

    public static FleetNodeConfig Node(bool enabled = true, string name = Worker, string url = "http://192.0.2.10:9000/v1", string api = "openai") =>
        new(name, url, "m", "worker", Workspace: Workspace, Api: api, EngineInstall: enabled ? new FleetEngineInstallConfig(true) : null);

    public static FleetConfig With(params FleetNodeConfig[] nodes) => 
        new("t", "conservative", false, nodes, new Dictionary<string, FleetToolConfig>());

    public async Task<string> StartAsync(string engine, string action = EngineAction.Install)
    {
        EngineConfirmation confirmation = await Service.ConfirmAsync(Worker, engine, action, CancellationToken.None);
        return Service.Start(Worker, engine, action, confirmation.Token);
    }

    public async Task<EngineJobStatus> EndOfAsync(string id)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (true)
        {
            EngineJobStatus job = Service.Jobs().Single(candidate => candidate.Id == id);
            if (job.State != "running")
            {
                return job;
            }

            await Task.Delay(10, limit.Token);
        }
    }

    private async Task<string> DownloadAsync(EngineFile file, string folder, Action<long> progress, CancellationToken cancellationToken)
    {
        await OnDownload(file, cancellationToken);
        string path = Path.Combine(folder, file.Name);
        await File.WriteAllTextAsync(path, "fake", cancellationToken);
        progress(file.Bytes);
        Downloaded.Add(folder);
        return path;
    }

    private sealed class NoOllama : IOllamaVersionProbe
    {
        public Task<string?> GetVersionAsync(Uri root, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
    }

    /// <summary>Keeps every script and file a machine gets, and answers the check script with <see cref="Facts"/>.</summary>
    internal sealed class FakeShells : IEngineShellFactory, IEngineShell
    {
        public const string GoodLinux = "arch=x86_64\nfree=500000000000\nram=68719476736\ngpu=NVIDIA RTX, 24576, 581.10, 8.9\nzstd=yes";

        public string Facts { get; set; } = GoodLinux;

        public Exception? OpenFailure { get; set; }

        public Func<string, RemoteResult> Respond { get; set; } = _ => new RemoteResult(0, string.Empty, string.Empty);

        public List<string> Scripts { get; } = [];

        public List<string> Sent { get; } = [];

        public bool IsWindowsService { get; set; }

        public IEngineShell OpenLocal() => throw new InvalidOperationException("No test may open a shell on this computer.");

        public Task<IEngineShell> OpenRemoteAsync(string machine, FleetWorkerWorkspaceConfig workspace, CancellationToken cancellationToken) =>
            OpenFailure is null ? Task.FromResult<IEngineShell>(this) : Task.FromException<IEngineShell>(OpenFailure);

        public Task<RemoteResult> RunAsync(string script, TimeSpan limit, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (script == EngineScripts.For(windows: false).Facts())
            {
                return Task.FromResult(new RemoteResult(0, Facts, string.Empty));
            }

            Scripts.Add(script);
            return Task.FromResult(Respond(script));
        }

        public Task SendAsync(string localFile, string remoteFolder, Action<long> progress, CancellationToken cancellationToken)
        {
            Sent.Add($"{remoteFolder}/{Path.GetFileName(localFile)}");
            return Task.CompletedTask;
        }

        public void Dispose()
        {
        }
    }
}
