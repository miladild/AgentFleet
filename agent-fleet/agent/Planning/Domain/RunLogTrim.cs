namespace AgentFleet;

/// <summary>
/// Keeps the run log within MaxEvents. A decision that looks back over the log (a step's automatic retries, its
/// repair rung, its rulings) reads the events of a step that is still open, so those are never dropped while the step is open.
/// Finished steps and plan-level events are read only in a few places, so the cap drops those first, oldest first.
/// </summary>
internal static class RunLogTrim
{
    /// <summary>The number of events the run log is trimmed back to.</summary>
    public const int MaxEvents = 400;

    /// <summary>
    /// The most events a run log may hold. Past this many the log drops its oldest events whatever they are (see the
    /// summary of Trim).
    /// </summary>
    public const int HardMaxEvents = 2000;

    /// <summary>
    /// The events to keep, in their original order. Only events that no decision reads are dropped, until the log is back at
    /// MaxEvents: the first event, the newest plan-level retry approval, the events of steps that are not done and the last
    /// step-done event of each done step are kept. A log that is still longer than HardMaxEvents then loses its oldest events,
    /// whatever they are, apart from the first.
    /// </summary>
    public static List<PlanRunEvent> Trim(IReadOnlyList<PlanStep> steps, IReadOnlyList<PlanRunEvent> events)
    {
        if (events.Count <= MaxEvents)
        {
            return [.. events];
        }

        List<PlanRunEvent> kept = DropUnreadHistory(steps, [.. events]);
        return kept.Count <= HardMaxEvents
            ? kept
            : [kept[0], .. kept.Skip(kept.Count - (HardMaxEvents - 1))];
    }

    // Drops the oldest unprotected events until the log is back at MaxEvents or only protected events are left.
    private static List<PlanRunEvent> DropUnreadHistory(IReadOnlyList<PlanStep> steps, PlanRunEvent[] all)
    {
        bool[] keep = ProtectedEvents(steps, all);
        int excess = all.Length - MaxEvents;
        var kept = new List<PlanRunEvent>(all.Length);
        for (int index = 0; index < all.Length; index++)
        {
            if (!keep[index] && excess > 0)
            {
                excess--;
                continue;
            }

            kept.Add(all[index]);
        }

        return kept;
    }

    private static bool[] ProtectedEvents(IReadOnlyList<PlanStep> steps, PlanRunEvent[] events)
    {
        HashSet<int> open = steps.Where(step => !step.IsDone).Select(step => step.Id).ToHashSet();
        bool[] keep = new bool[events.Length];
        keep[0] = true;

        int newestApproval = Array.FindLastIndex(events, runEvent => runEvent.Kind == RunEventKind.RetryApproved && runEvent.StepId is null);
        if (newestApproval >= 0)
        {
            keep[newestApproval] = true;
        }

        for (int index = 0; index < events.Length; index++)
        {
            if (events[index].StepId is { } stepId && open.Contains(stepId))
            {
                keep[index] = true;
            }
        }

        foreach (int index in LastStepDoneOfDoneSteps(steps, events))
        {
            keep[index] = true;
        }

        return keep;
    }

    private static IEnumerable<int> LastStepDoneOfDoneSteps(IReadOnlyList<PlanStep> steps, PlanRunEvent[] events)
    {
        HashSet<int> done = steps.Where(step => step.IsDone).Select(step => step.Id).ToHashSet();
        var last = new Dictionary<int, int>();
        for (int index = 0; index < events.Length; index++)
        {
            if (events[index].Kind == RunEventKind.StepDone && events[index].StepId is { } stepId && done.Contains(stepId))
            {
                last[stepId] = index;
            }
        }

        return last.Values;
    }
}
