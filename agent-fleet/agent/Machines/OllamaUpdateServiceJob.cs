using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace AgentFleet;

// One update of one Ollama address as a background job: its state, progress and final result.
internal sealed partial class OllamaUpdateService
{
    // ---- A job -----------------------------------------------------------------------------------------------

    private sealed class Job
    {
        private readonly object _gate = new();

        private Job(string id, Endpoint endpoint, string method, string fromVersion, OllamaRelease release, DateTimeOffset queuedAt)
        {
            Id = id;
            Root = endpoint.Root;
            Nodes = endpoint.Nodes.Select(node => node.Name).ToList();
            Method = method;
            FromVersion = fromVersion;
            Release = release;
            UpdateConfig = endpoint.Updatable?.OllamaUpdate;
            StartedAtUtc = queuedAt;
        }

        public string Id { get; }

        public Uri Root { get; }

        public IReadOnlyList<string> Nodes { get; }

        public string Method { get; }

        public string FromVersion { get; }

        public OllamaRelease Release { get; }

        public FleetOllamaUpdateConfig? UpdateConfig { get; }

        public DateTimeOffset StartedAtUtc { get; }

        public string State { get; private set; } = Queued;

        public string Status { get; private set; } = "waiting for its turn";

        public string? FinalVersion { get; private set; }

        public string? Error { get; private set; }

        public DateTimeOffset? FinishedAtUtc { get; private set; }

        public static Job Begin(Endpoint endpoint, string method, string fromVersion, OllamaRelease release, DateTimeOffset queuedAt) =>
            new(Guid.NewGuid().ToString("N")[..16], endpoint, method, fromVersion, release, queuedAt);

        public void MarkRunning()
        {
            lock (_gate)
            {
                State = Running;
                Status = "starting";
            }
        }

        public void Report(string status)
        {
            lock (_gate)
            {
                Status = status;
            }
        }

        public void Succeed(string finalVersion)
        {
            lock (_gate)
            {
                State = Done;
                Status = $"updated to {finalVersion}";
                FinalVersion = finalVersion;
                FinishedAtUtc = DateTimeOffset.UtcNow;
            }
        }

        public void Fail(string error)
        {
            lock (_gate)
            {
                State = Failed;
                Status = "failed";
                Error = error;
                FinishedAtUtc = DateTimeOffset.UtcNow;
            }
        }

        public OllamaUpdateStatus Snapshot()
        {
            lock (_gate)
            {
                return new OllamaUpdateStatus(Id, Root.AbsoluteUri, Nodes, Method, State, Status, FromVersion, Release.Version, FinalVersion, Error, StartedAtUtc, FinishedAtUtc);
            }
        }

    }
}
