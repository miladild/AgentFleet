namespace AgentFleet;

using WorkSnapshot = AgentFleet.PlanTools.WorkSnapshot;
using GitState = AgentFleet.PlanGitRepository.GitState;

/// <summary>Takes the snapshot of the project's work before an attempt.</summary>
internal sealed partial class PlanWorkSnapshots
{
    /// <summary>
    /// The files git sees as changed or new (not ignored) before an attempt, with their contents. Measured: a model on
    /// its last round ran `git checkout HEAD -- src/server/marketHours.ts` and threw away its own step's work; nothing
    /// is committed between steps, so `git checkout -- .`, `git stash` or `git clean` would throw away every earlier
    /// step's. Null outside a git working tree or when git is missing.
    /// </summary>
    internal async Task<WorkSnapshot?> SnapshotWorkAsync(PlanRecord plan, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(plan.WorkingDirectory) || !Directory.Exists(plan.WorkingDirectory))
        {
            return null;
        }

        try
        {
            if (await _git.GitStateAsync(plan.WorkingDirectory, cancellationToken) is not { } state)
            {
                return null;
            }

            return await CaptureWorkAsync(state, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null;
        }
    }

    // Reads the changed and new files that fit the size limits, and sorts every entry into the snapshot's sets.
    private static async Task<WorkSnapshot> CaptureWorkAsync(GitState state, CancellationToken cancellationToken)
    {
        var files = new Dictionary<string, byte[]>(PathComparison.Comparer);
        var untracked = new HashSet<string>(PathComparison.Comparer);
        var deleted = new HashSet<string>(PathComparison.Comparer);
        var uncaptured = new HashSet<string>(PathComparison.Comparer);
        long total = 0;
        foreach (PlanGitRepository.GitEntry entry in state.Entries)
        {
            if (entry.Deleted)
            {
                deleted.Add(entry.FullPath);
                continue;
            }

            if (entry.Untracked)
            {
                untracked.Add(entry.FullPath);
            }

            var info = new FileInfo(entry.FullPath);
            if (!info.Exists)
            {
                continue;
            }

            if (info.Length <= MaxSnapshotFileBytes && total + info.Length <= MaxSnapshotBytes)
            {
                files[entry.FullPath] = await File.ReadAllBytesAsync(entry.FullPath, cancellationToken);
                total += info.Length;
            }
            else
            {
                uncaptured.Add(entry.FullPath);
            }
        }

        return new WorkSnapshot(state.Head, files, untracked, deleted, uncaptured);
    }
}
