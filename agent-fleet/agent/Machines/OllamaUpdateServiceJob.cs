
namespace AgentFleet;

/// <summary>
/// Holds one Ollama update of one address as a background job, with its state, progress and final result.
/// </summary>
internal sealed partial class OllamaUpdateService
{
    // ---- A job -----------------------------------------------------------------------------------------------

    private sealed class Job : BackgroundJob
    {
        private Job(string id, Endpoint endpoint, OllamaUpdateTarget target, DateTimeOffset queuedAt) : base(JobState.Queued, queuedAt)
        {
            Id = id;
            Root = endpoint.Root;
            Nodes = endpoint.Nodes.Select(node => node.Name).ToList();
            Method = target.Method;
            FromVersion = target.FromVersion;
            Release = target.Release;
            UpdateConfig = endpoint.Updatable?.OllamaUpdate;
        }

        public string Id { get; }

        public Uri Root { get; }

        public IReadOnlyList<string> Nodes { get; }

        public string Method { get; }

        public string FromVersion { get; }

        public OllamaRelease Release { get; }

        public FleetOllamaUpdateConfig? UpdateConfig { get; }

        public string Status { get; private set; } = "waiting for its turn";

        public string? FinalVersion { get; private set; }

        public static Job Begin(Endpoint endpoint, OllamaUpdateTarget target, DateTimeOffset queuedAt) =>
            new(Guid.NewGuid().ToString("N")[..16], endpoint, target, queuedAt);

        public void MarkRunning()
        {
            lock (Gate)
            {
                State = JobState.Running;
                Status = "starting";
            }
        }

        public void Report(string status)
        {
            lock (Gate)
            {
                Status = status;
            }
        }

        public void Succeed(string finalVersion)
        {
            lock (Gate)
            {
                State = JobState.Done;
                Status = $"updated to {finalVersion}";
                FinalVersion = finalVersion;
                FinishedAtUtc = DateTimeOffset.UtcNow;
            }
        }

        public void Fail(string error)
        {
            lock (Gate)
            {
                State = JobState.Failed;
                Status = "failed";
                Error = error;
                FinishedAtUtc = DateTimeOffset.UtcNow;
            }
        }

        public OllamaUpdateStatus Snapshot()
        {
            lock (Gate)
            {
                return new OllamaUpdateStatus(Id, Root.AbsoluteUri, Nodes, Method, State.ToWire(), Status, FromVersion, Release.Version, FinalVersion, Error, StartedAtUtc, FinishedAtUtc);
            }
        }
    }
}
