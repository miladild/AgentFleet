using System.Collections.Concurrent;

namespace AgentFleet;

// What each step looked like when it first started, kept per "plan:step" key (ordinal comparison): the files the step found in
// the project, the text of the files it lists, the files it must create, and the work snapshot taken before its first model call.
// Each map is first write wins, so the first value recorded for a step is the one read back and a retry does not move the baseline.
// The caller computes each value before recording it, so a value is computed even when the step already has one. Nothing here is
// cleared when a run ends, except the work snapshots of a plan that has finished (see RemoveWorkSnapshots).
internal sealed class StepStartSnapshots
{
    private readonly ConcurrentDictionary<string, HashSet<string>> _filesAtStart = new(StringComparer.Ordinal);

    // The text of the files a step lists, as they were when it first started: the repair packet says what changed since.
    private readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, string>> _contentAtStart = new(StringComparer.Ordinal);

    // The files a step names that do not exist when it first starts: it is expected to create them, and is not done until they exist.
    private readonly ConcurrentDictionary<string, string[]> _filesToCreate = new(StringComparer.Ordinal);

    private readonly ConcurrentDictionary<string, PlanTools.WorkSnapshot> _workSnapshots = new(StringComparer.Ordinal);

    private static string KeyOf(string planId, int stepId) => $"{planId}:{stepId}";

    public void AddFilesAtStart(string planId, int stepId, HashSet<string> files) => _filesAtStart.TryAdd(KeyOf(planId, stepId), files);

    public HashSet<string>? FilesAtStart(string planId, int stepId) => _filesAtStart.GetValueOrDefault(KeyOf(planId, stepId));

    public void AddContentAtStart(string planId, int stepId, IReadOnlyDictionary<string, string> contents) =>
        _contentAtStart.TryAdd(KeyOf(planId, stepId), contents);

    public IReadOnlyDictionary<string, string>? ContentAtStart(string planId, int stepId) =>
        _contentAtStart.GetValueOrDefault(KeyOf(planId, stepId));

    public void AddFilesToCreate(string planId, int stepId, string[] files) => _filesToCreate.TryAdd(KeyOf(planId, stepId), files);

    public string[]? FilesToCreate(string planId, int stepId) => _filesToCreate.GetValueOrDefault(KeyOf(planId, stepId));

    public void AddWorkSnapshot(string planId, int stepId, PlanTools.WorkSnapshot snapshot) =>
        _workSnapshots.TryAdd(KeyOf(planId, stepId), snapshot);

    public PlanTools.WorkSnapshot? WorkSnapshotAt(string planId, int stepId) => _workSnapshots.GetValueOrDefault(KeyOf(planId, stepId));

    // The keys of a plan's work snapshots: keys are "plan:step", so they are the ones with the plan's prefix.
    public string[] WorkSnapshotKeys(string planId)
    {
        string prefix = planId + ":";
        return _workSnapshots.Keys.Where(key => key.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
    }

    // Removes a finished plan's work snapshots. The other maps are kept.
    public void RemoveWorkSnapshots(string planId)
    {
        foreach (string key in WorkSnapshotKeys(planId))
            _workSnapshots.TryRemove(key, out _);
    }
}
