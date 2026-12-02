namespace AgentFleet;

/// <summary>
/// Keeps background jobs by key and drops the ones that ended more than fifteen minutes ago. Every method takes one
/// lock, so jobs can be added, read and pruned from any thread.
/// </summary>
/// <typeparam name="TJob">The kind of job the registry keeps.</typeparam>
internal sealed class JobRegistry<TJob> where TJob : BackgroundJob
{
    private readonly object _gate = new();
    private readonly Dictionary<string, TJob> _jobs = new(StringComparer.Ordinal);

    /// <summary>Stores a job under a key, replacing any job already stored under it.</summary>
    /// <param name="key">The key the job is looked up by.</param>
    /// <param name="job">The job to store.</param>
    /// <returns>The stored job.</returns>
    internal TJob Add(string key, TJob job)
    {
        lock (_gate)
        {
            _jobs[key] = job;
            return job;
        }
    }

    /// <summary>
    /// Stores the job that <paramref name="choose"/> returns, given the job already stored under the key (null when there is none).
    /// A start request uses this to reuse a job that is still running.
    /// </summary>
    /// <param name="key">The key the job is looked up by.</param>
    /// <param name="choose">Returns the job to store.</param>
    /// <returns>The stored job.</returns>
    internal TJob Upsert(string key, Func<TJob?, TJob> choose)
    {
        lock (_gate)
        {
            _jobs.TryGetValue(key, out TJob? existing);
            TJob job = choose(existing);
            _jobs[key] = job;
            return job;
        }
    }

    /// <summary>Returns the job stored under a key, or null when there is none.</summary>
    /// <param name="key">The key the job is looked up by.</param>
    internal TJob? Get(string key)
    {
        lock (_gate)
        {
            return _jobs.TryGetValue(key, out TJob? job) ? job : null;
        }
    }

    /// <summary>Returns a copy of the list of every stored job.</summary>
    internal IReadOnlyList<TJob> All()
    {
        lock (_gate)
        {
            return _jobs.Values.ToList();
        }
    }

    /// <summary>Drops every job that ended more than fifteen minutes before <paramref name="now"/>.</summary>
    /// <param name="now">The time to measure the age of each finished job from.</param>
    internal void Prune(DateTimeOffset now)
    {
        lock (_gate)
        {
            foreach (string key in _jobs.Where(pair => pair.Value.IsPrunable(now)).Select(pair => pair.Key).ToList())
            {
                _jobs.Remove(key);
            }
        }
    }
}
