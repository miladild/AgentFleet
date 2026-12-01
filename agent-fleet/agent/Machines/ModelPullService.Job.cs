using System.Text.Json;

namespace AgentFleet;

internal sealed partial class ModelPullService
{
    private sealed class Job
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, (long Completed, long Total)> _layers = new(StringComparer.Ordinal);
        private int _started;

        private Job(string id, Uri root, string model)
        {
            Id = id;
            Root = root;
            Model = model;
        }

        public string Id { get; }

        public Uri Root { get; }

        public string Model { get; }

        public CancellationTokenSource Cancellation { get; } = new();

        public string State { get; private set; } = Running;

        public string Status { get; private set; } = "starting";

        public string? Error { get; private set; }

        public DateTimeOffset StartedAtUtc { get; } = DateTimeOffset.UtcNow;

        public DateTimeOffset? FinishedAtUtc { get; private set; }

        public static Job Begin(string id, Uri root, string model) => new(id, root, model);

        public bool TryClaimStart() => Interlocked.Exchange(ref _started, 1) == 0;

        /// <summary>Reads one line of Ollama's progress stream. False when it reported an error.</summary>
        public bool Apply(string line)
        {
            using JsonDocument document = JsonDocument.Parse(line);
            JsonElement root = document.RootElement;
            lock (_gate)
            {
                if (root.TryGetProperty("error", out JsonElement error))
                {
                    Error = ExplainError(error.GetString() ?? "Ollama reported an error.", Model);
                    State = Failed;
                    FinishedAtUtc = DateTimeOffset.UtcNow;
                    return false;
                }

                if (root.TryGetProperty("status", out JsonElement status))
                {
                    Status = status.GetString() ?? Status;
                }

                if (root.TryGetProperty("digest", out JsonElement digest) && digest.GetString() is { } layer &&
                    root.TryGetProperty("total", out JsonElement total) && total.TryGetInt64(out long totalBytes))
                {
                    long completed = root.TryGetProperty("completed", out JsonElement done) && done.TryGetInt64(out long doneBytes) ? doneBytes : 0;
                    _layers[layer] = (Math.Min(completed, totalBytes), totalBytes);
                }

                return true;
            }
        }

        public void Complete()
        {
            lock (_gate)
            {
                if (State != Running)
                {
                    return;
                }

                // Ollama ends a good download with "success"; a stream that stops short of it did not finish.
                if (string.Equals(Status, "success", StringComparison.OrdinalIgnoreCase))
                {
                    State = Done;
                }
                else
                {
                    State = Failed;
                    Error = "The download stopped before it finished. Try again; Ollama resumes where it left off.";
                }

                FinishedAtUtc = DateTimeOffset.UtcNow;
            }
        }

        public void Fail(string error)
        {
            lock (_gate)
            {
                State = Failed;
                Error = error;
                FinishedAtUtc = DateTimeOffset.UtcNow;
            }
        }

        public void Cancel()
        {
            lock (_gate)
            {
                State = Cancelled;
                Status = "cancelled";
                FinishedAtUtc = DateTimeOffset.UtcNow;
            }
        }

        public ModelPullStatus Snapshot()
        {
            lock (_gate)
            {
                long completed = _layers.Values.Sum(layer => layer.Completed);
                long total = _layers.Values.Sum(layer => layer.Total);
                return new ModelPullStatus(Id, Root.AbsoluteUri, Model, State, Status, completed, total, Error, StartedAtUtc, FinishedAtUtc);
            }
        }
    }
}
