
namespace AgentFleet;

/// <summary>The outcome of <see cref="StepBaselines.Ensure"/>: the state recorded, the reason it was recorded again (null the first time), and whether it reached disk.</summary>
internal sealed record BaselineRecording(StepBaseline Baseline, string? RetakenReason, bool Saved);

/// <summary>
/// What the runner records about a step before its first model call (the step's starting state), kept beside the plan on disk so
/// that a retry, a re-approval or a restart reads the same state. A memory cache sits in front of <see cref="StepBaselineStore"/>
/// because parallel steps use it at the same time; every member takes the one lock.
/// A stopped step keeps its state, unless the project changed while it was stopped. <see cref="Leave"/> writes a stop mark with the
/// project's fingerprint when a step stops, and <see cref="EnterAsync"/> compares it when the step starts again. A different, missing
/// or damaged mark takes the state again, carrying the files the step had to create, so files that someone else added while the step
/// was stopped are not charged to it. The files a step must create never change.
/// </summary>
internal sealed partial class StepBaselines(StepBaselineStore store)
{
    private sealed record Entry(StepBaseline Baseline, bool Saved);

    // A stop mark taken off a step, with the starting state the step stopped with.
    private sealed record StoppedStep(string Mark, StepBaseline Old);

    private const string ChangedWhileStoppedReason = "the project changed while the step was stopped";

    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _memory = new(StringComparer.Ordinal);

    /// <summary>The fingerprint of a step: upper-case hex SHA-256 of its kind and listed files. A change to either makes a stored state stale.</summary>
    internal static string FingerprintOf(PlanStep step) =>
        Sha256Hex.Upper((step.Kind ?? string.Empty) + "\n" + string.Join("\n", step.Files));

    /// <summary>
    /// The step's recorded starting state, from memory or from disk, or null when there is none. A memory entry whose fingerprint
    /// that differs from the step's fingerprint is dropped.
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

    /// <summary>
    /// Records that a step is stopping: writes a stop mark with the project's fingerprint, when the step has a starting state and the
    /// plan has a project folder. Nothing is written otherwise.
    /// </summary>
    internal void Leave(PlanRecord plan, PlanStep step)
    {
        if (string.IsNullOrWhiteSpace(plan.WorkingDirectory) || Get(plan, step) is null)
        {
            return;
        }

        store.SaveStopMark(plan.Id, step.Id, ProjectFingerprint.Of(plan.WorkingDirectory));
    }

    /// <summary>
    /// Called when a step starts again. The recorded state is kept when the project is as the stop mark says it was. Otherwise the state
    /// is taken again with <paramref name="takeAgain"/>, given the files the step had to create, and the result says why. Returns null
    /// when nothing was taken again: no stop mark, no state, or an unchanged project. A missing, damaged or unmatched mark counts as a
    /// change. When <paramref name="takeAgain"/> fails, the mark is put back and the exception is rethrown. The lock is not held across
    /// the await.
    /// </summary>
    internal async Task<BaselineRecording?> EnterAsync(PlanRecord plan, PlanStep step, Func<IReadOnlyList<string>, Task<StepBaseline>> takeAgain)
    {
        StoppedStep? stopped = TakeStoppedStep(plan, step);
        if (stopped is null)
        {
            return null;
        }

        string? now = ProjectFingerprint.Of(plan.WorkingDirectory);
        if (stopped.Mark.Length > 0 && now is not null && stopped.Mark == now)
        {
            return null;
        }

        StepBaseline fresh = await TakeAgainOrRestoreMarkAsync(plan, step, stopped, takeAgain);
        return StoreTakenAgain(plan, step, fresh);
    }

    // Takes the stop mark off the step, with the state it stopped with, under the lock. Null when there is no mark or no state.
    private StoppedStep? TakeStoppedStep(PlanRecord plan, PlanStep step)
    {
        lock (_gate)
        {
            string? mark = store.TakeStopMark(plan.Id, step.Id);
            if (mark is null)
            {
                return null;
            }

            return GetLocked(plan, step) is { } current ? new StoppedStep(mark, current) : null;
        }
    }

    private async Task<StepBaseline> TakeAgainOrRestoreMarkAsync(PlanRecord plan, PlanStep step, StoppedStep stopped,
        Func<IReadOnlyList<string>, Task<StepBaseline>> takeAgain)
    {
        try
        {
            return await takeAgain(stopped.Old.FilesToCreate);
        }
        catch
        {
            store.SaveStopMark(plan.Id, step.Id, stopped.Mark.Length == 0 ? null : stopped.Mark);
            throw;
        }
    }

    private BaselineRecording StoreTakenAgain(PlanRecord plan, PlanStep step, StepBaseline fresh)
    {
        lock (_gate)
        {
            store.Delete(plan.Id, step.Id);
            bool saved = HasProjectFolder(plan) && store.Save(plan.Id, step.Id, plan.WorkingDirectory!, fresh);
            _memory[KeyOf(plan.Id, step.Id)] = new Entry(fresh, saved);
            return new BaselineRecording(fresh, ChangedWhileStoppedReason, saved);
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
    /// Removes the starting states that a plan does not need, on disk: a plan that is missing, done or rejected loses its whole folder;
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
                catch (Exception exception) when (FileErrors.IsExpectedOrJson(exception))
                {
                    continue;
                }

                if (plan is null || plan.Status is PlanStatus.Done or PlanStatus.Rejected)
                {
                    store.DeletePlan(planId);
                    continue;
                }

                HashSet<int> open = [.. plan.Steps.Where(step => !step.IsDone).Select(step => step.Id)];
                foreach (int stepId in store.StepIds(planId).Where(stepId => !open.Contains(stepId)).ToArray())
                {
                    store.Delete(planId, stepId);
                }
            }
        }
    }

    /// <summary>The names of the project files the step found when it started, or null when no starting state is recorded.</summary>
    internal IReadOnlySet<string>? FilesAtStart(PlanRecord plan, PlanStep step) => Get(plan, step)?.FilesAtStart;

    /// <summary>The text of the files the step lists, as read when it started, or null when no starting state is recorded.</summary>
    internal IReadOnlyDictionary<string, string>? ContentAtStart(PlanRecord plan, PlanStep step) => Get(plan, step)?.ContentAtStart;

    /// <summary>The files the step must create that did not exist when it started, or null when no starting state is recorded.</summary>
    internal IReadOnlyList<string>? FilesToCreate(PlanRecord plan, PlanStep step) => Get(plan, step)?.FilesToCreate;

    /// <summary>The git work snapshot taken when the step started, or null when none was taken or no starting state is recorded.</summary>
    internal WorkSnapshot? WorkSnapshotAt(PlanRecord plan, PlanStep step) => Get(plan, step)?.Work;

    /// <summary>The tests the step's check named before the step's changes, or null when no such run is known.</summary>
    internal TestRunNames? TestsBefore(PlanRecord plan, PlanStep step) => store.LoadTests(plan.Id, step.Id);

    /// <summary>Keeps the tests of the first check run known for the step. Later calls change nothing.</summary>
    internal void KeepTestsBefore(PlanRecord plan, PlanStep step, TestRunNames tests) => store.SaveTests(plan.Id, step.Id, tests);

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
