namespace AgentFleet;

// Choosing a machine for a step, the run lease, whether a step is ready to start, and appending to the run log.
internal sealed partial class FleetPlanStore
{
    /// <summary>Cross-process plan lease; the OS releases it automatically if the backend exits.</summary>
    public FileStream? TryAcquireRunLease(string id)
    {
        if (!IsValidId(id)) return null;
        try
        {
            return new FileStream(PathFor(id) + ".lease", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1,
                FileOptions.WriteThrough);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Changes the next route only while the step is waiting or has failed.</summary>
    public PlanRecord? SelectMachine(string id, int stepId, string? machine, out string? error)
    {
        error = null;
        if (!IsValidId(id))
        {
            return null;
        }

        lock (_lock)
        {
            PlanRecord? current = Get(id);
            if (current is null)
            {
                return null;
            }

            PlanStep? step = current.Steps.FirstOrDefault(candidate => candidate.Id == stepId);
            if (step is null)
            {
                error = "That step no longer exists.";
                return current;
            }

            bool editable =
                (current.Status == PlanStatus.AwaitingApproval && step.Status == StepStatus.Pending) ||
                (current.Status == PlanStatus.Blocked && StepStatus.IsStopped(step.Status) && !HasRunningParallelPeer(current, step)) ||
                (current.Status == PlanStatus.Running && step.Status == StepStatus.Parked) ||
                ((current.Status is PlanStatus.Approved or PlanStatus.Running or PlanStatus.Blocked) &&
                    step.Status == StepStatus.Pending && IsReady(current, step) && !HasRunningParallelPeer(current, step));
            if (!editable)
            {
                error = step.Status == StepStatus.Running
                    ? "This step is running and cannot be moved."
                    : "This step is waiting for an earlier step, or the plan is no longer editable.";
                return current;
            }

            if (string.Equals(step.Machine, machine, StringComparison.OrdinalIgnoreCase))
            {
                return current;
            }

            DateTimeOffset now = DateTimeOffset.UtcNow;
            IReadOnlyList<PlanStep> steps = current.Steps
                .Select(candidate => candidate.Id == stepId ? candidate with { Machine = machine } : candidate)
                .ToList();
            var routeEvent = new PlanRunEvent(
                now,
                stepId,
                null,
                RunEventKind.MachineSelected,
                step.Tier,
                null,
                machine is null
                    ? $"Automatic routing restored; requested tier remains {step.Tier}."
                    : $"Machine selected by the user; requested tier remains {step.Tier}.",
                ModelNode: null,
                WorkspaceNode: machine);
            List<PlanRunEvent> events = [.. current.Events ?? [], routeEvent];
            if (events.Count > MaxEvents)
            {
                events = [events[0], .. events.Skip(events.Count - (MaxEvents - 1))];
            }

            PlanRecord updated = current with { Steps = steps, Events = events, UpdatedUtc = now };
            Save(updated);
            return updated;
        }
    }

    private static bool IsReady(PlanRecord plan, PlanStep step) => PlanGraph.IsReady(plan, step);

    private static bool HasRunningParallelPeer(PlanRecord plan, PlanStep step) =>
        step.ParallelGroup is not null && plan.Steps.Any(candidate =>
            candidate.Id != step.Id && candidate.ParallelGroup == step.ParallelGroup && candidate.Status == StepStatus.Running);

    // Appends to the run log. Bounded, so a plan that retries for days cannot grow its file without
    // limit: the oldest lines go first, but the first line (when the run started) is kept.
    public PlanRecord? AddEvent(
        string id,
        int? stepId,
        int? attempt,
        string kind,
        string? tier = null,
        string? node = null,
        string detail = "",
        string? modelNode = null,
        string? workspaceNode = null,
        string? failureClass = null,
        string? failureSignature = null,
        int? failureSignatureSize = null,
        int? filesChanged = null,
        int? toolCalls = null,
        bool? editToolCalled = null,
        int? rung = null,
        int? round = null,
        IReadOnlyList<string>? changedFiles = null,
        int? durationSeconds = null,
        string? checkBefore = null,
        string? checkAfter = null,
        string? model = null,
        int? contextCeiling = null,
        int? loopGuardNotes = null,
        string? outcomeClass = null,
        double? seconds = null)
    {
        string text = detail ?? string.Empty;
        int limit = kind == RunEventKind.FilesChanged ? MaxFilesChangedCharacters
            : kind == RunEventKind.TestRuling ? MaxRulingDetailCharacters : MaxEventDetailCharacters;
        if (text.Length > limit)
        {
            text = text[..limit].TrimEnd() + "...";
        }

        var entry = new PlanRunEvent(DateTimeOffset.UtcNow, stepId, attempt, kind, tier, node, text, modelNode, workspaceNode,
            failureClass, failureSignature, failureSignatureSize, filesChanged, toolCalls, editToolCalled, rung, round,
            changedFiles is { Count: > 0 } ? changedFiles.Take(MaxChangedFilesPerEvent).ToList() : null, durationSeconds,
            Shorten(checkBefore), Shorten(checkAfter), model, contextCeiling, loopGuardNotes, outcomeClass, seconds);
        return Update(id, plan =>
        {
            List<PlanRunEvent> events = [.. plan.Events ?? [], entry];
            if (events.Count > MaxEvents)
            {
                events = [events[0], .. events.Skip(events.Count - (MaxEvents - 1))];
            }

            return plan with { Events = events };
        });
    }
}
