namespace AgentFleet.Tests;

/// <summary>
/// A worker session that behaves like a healthy Linux worker: it answers, syncs and reconnects without error. A test fake
/// derives from it and overrides only the members it counts or fails.
/// </summary>
internal abstract class StubWorkerSession(string machine) : IWorkerWorkspaceSession
{
    public string Machine => machine;

    public string Platform => "linux";

    public TimeSpan CommandTimeout { get; set; } = TimeSpan.FromMinutes(2);

    public virtual Task<bool> AnswersAsync(CancellationToken cancellationToken) => Task.FromResult(true);

    public virtual string SnapshotId() => "synthetic-snapshot";

    public virtual Dictionary<string, string> BaselineHashes() => new(StringComparer.OrdinalIgnoreCase) { ["a.cs"] = "baseline" };

    public virtual IDisposable Enter() => NoopDisposable.Instance;

    public virtual Task SyncToHubAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public virtual Task RefreshFromHubAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public virtual Task ReconnectAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public virtual Task<IReadOnlyList<string>> RestoreFrozenTestsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    public virtual void Dispose()
    {
    }
}
