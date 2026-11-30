using System.Security.Cryptography;
using System.Text;

namespace AgentFleet;

/// <summary>The outcome of <see cref="StepBaselines.Ensure"/>: the state recorded, the reason it was recorded again (null the first time), and whether it reached disk.</summary>
internal sealed record BaselineRecording(StepBaseline Baseline, string? RetakenReason, bool Saved);

/// <summary>
/// What the runner records about a step before its first model call (the step's starting state), kept beside the plan on disk so
/// that a retry, a re-approval or a restart reads the same state. A memory cache sits in front of <see cref="StepBaselineStore"/>
/// because parallel steps use it at the same time; every member takes the one lock.
/// </summary>
internal sealed class StepBaselines(StepBaselineStore store)
{
    private sealed record Entry(StepBaseline Baseline, bool Saved);

    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _memory = new(StringComparer.Ordinal);

    /// <summary>The fingerprint of a step: upper-case hex SHA-256 of its kind and listed files. A change to either makes a stored state stale.</summary>
    internal static string FingerprintOf(PlanStep step) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes((step.Kind ?? string.Empty) + "\n" + string.Join("\n", step.Files))));

    /// <summary>
    /// The step's recorded starting state, from memory or from disk, or null when there is none. A memory entry whose fingerprint
    /// no longer matches the step is dropped.
    /// </summary>
    internal StepBaseline? Get(PlanRecord plan, PlanStep step)
    {
        lock (_gate)
        {
            return GetLocked(plan, step);
        }
    }

    /// <summary>
    /// Records the step's starting state with <paramref name="take"/>, unless one is already recorded. First write wins: when a state
    /// exists, nothing is recorded and <paramref name="take"/> is not called. Returns null when nothing was recorded to disk (a state
    /// already exists, or the plan has no project folder); otherwise says what was recorded.
    /// </summary>
    internal BaselineRecording? Ensure(PlanRecord plan, PlanStep step, Func<StepBaseline> take)
    {
        lock (_gate)
        {
            if (GetLocked(plan, step) is not null)
            {
                return null;
            }

            StepBaseline baseline = take();
            string key = KeyOf(plan.Id, step.Id);
            if (!HasProjectFolder(plan))
            {
                _memory[key] = new Entry(baseline, Saved: false);
                return null;
            }

            string? retakenReason = null;
            if (store.HasBaseline(plan.Id, step.Id))
            {
                // An unusable stored state (damaged, or for files that have since changed) is read for its reason, then replaced.
                store.Load(plan.Id, step.Id, plan.WorkingDirectory!, baseline.StepFingerprint, out string? whyNot);
                retakenReason = whyNot ?? "the stored starting state was not usable";
                store.Delete(plan.Id, step.Id);
            }

            bool saved = store.Save(plan.Id, step.Id, plan.WorkingDirectory!, baseline);
            _memory[key] = new Entry(baseline, saved);
            return new BaselineRecording(baseline, retakenReason, saved);
        }
    }

    /// <summary>Forgets a step's starting state, in memory and on disk. Used when the step is done or skipped.</summary>
    internal void Forget(string planId, int stepId)
    {
        lock (_gate)
        {
            _memory.Remove(KeyOf(planId, stepId));
            store.Delete(planId, stepId);
        }
    }

    /// <summary>
    /// Drops a plan's memory entries that are saved on disk, so they are read back when needed. Entries that could not be saved stay
    /// in memory, since nothing else holds them.
    /// </summary>
    internal void ForgetPlanMemory(string planId)
    {
        lock (_gate)
        {
            string prefix = planId + ":";
            foreach (string key in _memory.Where(entry => entry.Value.Saved && entry.Key.StartsWith(prefix, StringComparison.Ordinal))
                         .Select(entry => entry.Key).ToArray())
            {
                _memory.Remove(key);
            }
        }
    }

    /// <summary>Removes all of a plan's starting states, in memory and on disk.</summary>
    internal void DeletePlan(string planId)
    {
        lock (_gate)
        {
            string prefix = planId + ":";
            foreach (string key in _memory.Keys.Where(key => key.StartsWith(prefix, StringComparison.Ordinal)).ToArray())
            {
                _memory.Remove(key);
            }

            store.DeletePlan(planId);
        }
    }

    /// <summary>
    /// Removes the starting states that are no longer needed, on disk: a plan that is missing, done or rejected loses its whole folder;
    /// any other plan loses the folders of its steps that are missing or done. A plan that cannot be read keeps its folder.
    /// </summary>
    internal void Sweep(Func<string, PlanRecord?> getPlan)
    {
        lock (_gate)
        {
            foreach (string planId in store.PlanIds())
            {
                PlanRecord? plan;
                try
                {
                    plan = getPlan(planId);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
                {
                    continue;
                }

                if (plan is null || plan.Status is PlanStatus.Done or PlanStatus.Rejected)
                {
                    store.DeletePlan(planId);
                    continue;
                }

                HashSet<int> open = plan.Steps.Where(step => step.Status != StepStatus.Done).Select(step => step.Id).ToHashSet();
                foreach (int stepId in store.StepIds(planId).Where(stepId => !open.Contains(stepId)).ToArray())
                {
                    store.Delete(planId, stepId);
                }
            }
        }
    }

    internal IReadOnlySet<string>? FilesAtStart(PlanRecord plan, PlanStep step) => Get(plan, step)?.FilesAtStart;

    internal IReadOnlyDictionary<string, string>? ContentAtStart(PlanRecord plan, PlanStep step) => Get(plan, step)?.ContentAtStart;

    internal IReadOnlyList<string>? FilesToCreate(PlanRecord plan, PlanStep step) => Get(plan, step)?.FilesToCreate;

    internal PlanTools.WorkSnapshot? WorkSnapshotAt(PlanRecord plan, PlanStep step) => Get(plan, step)?.Work;

    private StepBaseline? GetLocked(PlanRecord plan, PlanStep step)
    {
        string key = KeyOf(plan.Id, step.Id);
        string fingerprint = FingerprintOf(step);
        if (_memory.TryGetValue(key, out Entry? entry))
        {
            if (entry.Baseline.StepFingerprint == fingerprint)
            {
                return entry.Baseline;
            }

            _memory.Remove(key);
        }

        if (string.IsNullOrWhiteSpace(plan.WorkingDirectory))
        {
            return null;
        }

        StepBaseline? stored = store.Load(plan.Id, step.Id, plan.WorkingDirectory, fingerprint, out _);
        if (stored is not null)
        {
            _memory[key] = new Entry(stored, Saved: true);
        }

        return stored;
    }

    private static bool HasProjectFolder(PlanRecord plan) =>
        !string.IsNullOrWhiteSpace(plan.WorkingDirectory) && Directory.Exists(plan.WorkingDirectory);

    private static string KeyOf(string planId, int stepId) => planId + ":" + stepId.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
