namespace AgentFleet;

/// <summary>
/// The in-memory state of one probe job, and the record kept on disk for a job that was interrupted. This part holds the job type.
/// </summary>
internal sealed partial class FitProbeService
{
    private sealed record PersistedJob(string Id, string Node, string Model, string Root, string Address, bool Force, DateTimeOffset StartedAtUtc);

    private sealed class Job(string id, FitProbeTarget target, bool force, FitThresholds thresholds, DateTimeOffset? startedAtUtc = null)
        : BackgroundJob(JobState.Running, startedAtUtc ?? DateTimeOffset.UtcNow)
    {
        private readonly List<FitProbeSizeResult> _results = [];
        private int? _currentContext;

        public string Id { get; } = id;
        public string Node { get; } = target.Node;
        public string Model { get; } = target.Model;
        public Uri Root { get; } = target.Root;
        public string Address { get; } = target.Address;
        public bool Force { get; } = force;

        /// <summary>The reason the stop was requested, or the reason the job ended, when one was given.</summary>
        public string? CancelReason => Error;

        public void SetCurrent(int context) { lock (Gate) _currentContext = context; }
        public void AddResult(FitProbeSizeResult result) { lock (Gate) _results.Add(result); }

        /// <summary>Asks a running measurement to stop, recording why. False when the job has already ended.</summary>
        public bool RequestCancel(string reason)
        {
            lock (Gate)
            {
                if (State != JobState.Running) return false;
                Error = reason;
            }

            RequestCancel();
            return true;
        }

        /// <summary>Records how the job ended and when.</summary>
        public void Finish(JobState state, string? reason)
        {
            lock (Gate)
            {
                State = state;
                Error = reason;
                _currentContext = null;
                FinishedAtUtc = DateTimeOffset.UtcNow;
            }
        }

        public FitProbeJobSnapshot Snapshot()
        {
            lock (Gate)
            {
                FitPoint[] points = _results.Select(result => new FitPoint(
                    result.Context, ParseStatus(result.Status), result.GpuShare, result.TokensPerSecond,
                    result.LoadSeconds, result.Detail)).ToArray();
                return new FitProbeJobSnapshot(Id, Node, Model, State.ToWire(), _currentContext, _results.ToArray(),
                    FitProbe.Recommend(points, thresholds), StartedAtUtc, FinishedAtUtc, Error);
            }
        }
    }
}
