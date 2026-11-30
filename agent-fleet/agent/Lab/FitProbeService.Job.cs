namespace AgentFleet;

// The in-memory state of one probe job, and the record kept on disk for a job that was interrupted.
internal sealed partial class FitProbeService
{
    private sealed record PersistedJob(string Id, string Node, string Model, string Root, string Address, bool Force, DateTimeOffset StartedAtUtc);

    private sealed class Job(string id, string node, string model, Uri root, string address, bool force, FitThresholds thresholds,
        DateTimeOffset? startedAtUtc = null)
    {
        private readonly object _gate = new();
        private readonly List<FitProbeSizeResult> _results = [];
        private int? _currentContext;
        private string _state = "running";
        private DateTimeOffset? _finishedAtUtc;
        private string? _reason;

        public string Id { get; } = id;
        public string Node { get; } = node;
        public string Model { get; } = model;
        public Uri Root { get; } = root;
        public string Address { get; } = address;
        public bool Force { get; } = force;
        public DateTimeOffset StartedAtUtc { get; } = startedAtUtc ?? DateTimeOffset.UtcNow;
        public CancellationTokenSource Cancellation { get; } = new();

        public string State { get { lock (_gate) return _state; } }
        public DateTimeOffset? FinishedAtUtc { get { lock (_gate) return _finishedAtUtc; } }
        public string? CancelReason { get { lock (_gate) return _reason; } }

        public void SetCurrent(int context) { lock (_gate) _currentContext = context; }
        public void AddResult(FitProbeSizeResult result) { lock (_gate) _results.Add(result); }

        public bool RequestCancel(string reason)
        {
            lock (_gate)
            {
                if (_state != "running") return false;
                _reason = reason;
            }
            Cancellation.Cancel();
            return true;
        }

        public void Finish(string state, string? reason)
        {
            lock (_gate)
            {
                _state = state;
                _reason = reason;
                _currentContext = null;
                _finishedAtUtc = DateTimeOffset.UtcNow;
            }
        }

        public FitProbeJobSnapshot Snapshot()
        {
            lock (_gate)
            {
                FitPoint[] points = _results.Select(result => new FitPoint(
                    result.Context, ParseStatus(result.Status), result.GpuShare, result.TokensPerSecond,
                    result.LoadSeconds, result.Detail)).ToArray();
                return new FitProbeJobSnapshot(Id, Node, Model, _state, _currentContext, _results.ToArray(),
                    FitProbe.Recommend(points, thresholds), StartedAtUtc, _finishedAtUtc, _reason);
            }
        }
    }
}
