using System.Text;

namespace AgentFleet;

/// <summary>
/// Compaction that cannot lose anything: it writes a versioned summary of the older part of a context,
/// with the ids of the events it stands for, and deletes nothing. It is rule-based (no model call), so it
/// always works and always keeps the goal, the pending request and tool provenance. Pinned decisions are
/// not summarised at all: they are injected in full every time.
/// </summary>
internal static class ContextCompactor
{
    private const int MaxLines = 60;

    /// <summary>
    /// Writes a new summary of the older events in a context, when there are enough of them to be worth one.
    /// Returns null when nothing new can be summarised, so the caller knows no summary was written.
    /// </summary>
    public static FleetContextSummaryRecord? Compact(FleetContextStore store, string contextId, int keepRecentMessages = 6, int minimumEvents = 12)
    {
        IReadOnlyList<FleetContextEvent> events = store.AllEvents(contextId);
        List<FleetContextEvent>? old = EventsToCompact(events, keepRecentMessages, minimumEvents);
        if (old is null)
        {
            return null;
        }

        FleetContextSummaryRecord? previous = store.LatestSummary(contextId);
        long startSequence = previous?.EndSequence + 1 ?? old[0].Id;
        old = old.Where(e => e.Id >= startSequence).ToList();
        if (old.Count == 0)
        {
            return null;
        }

        return store.SaveSummary(contextId, startSequence, old[^1].Id, BuildSummaryText(events, old, previous),
            old.Select(e => e.Id).Take(5000).ToList());
    }

    // The events older than the recent messages, which a new summary may stand for. Null when there are too few to summarise.
    private static List<FleetContextEvent>? EventsToCompact(IReadOnlyList<FleetContextEvent> events, int keepRecentMessages, int minimumEvents)
    {
        List<FleetContextEvent> messages = events
            .Where(e => e.Kind is FleetContextEventKind.Message && ContextText.Role(e.Payload) is "user" or "assistant")
            .ToList();
        if (messages.Count <= keepRecentMessages)
        {
            return null;
        }

        long cutoff = messages[^keepRecentMessages].Id;
        List<FleetContextEvent> old = events
            .Where(e => e.Id < cutoff && e.Kind is not (FleetContextEventKind.Compaction or FleetContextEventKind.Checkpoint or FleetContextEventKind.Decision))
            .ToList();
        return old.Count < minimumEvents ? null : old;
    }

    private static string BuildSummaryText(IReadOnlyList<FleetContextEvent> events, List<FleetContextEvent> old, FleetContextSummaryRecord? previous)
    {
        var text = new StringBuilder();
        if (previous is not null)
        {
            text.AppendLine($"Before that (summary v{previous.Version}): {ContextText.Clip(previous.Text, 1500)}");
            text.AppendLine();
        }

        FleetContextEvent? firstUser = events.FirstOrDefault(IsUserRequest);
        if (firstUser is not null)
        {
            text.AppendLine($"Goal (first request): {ContextText.Clip(ContextText.MessageText(firstUser.Payload), 500)}");
        }

        FleetContextEvent? lastOldUser = old.LastOrDefault(IsUserRequest);
        if (lastOldUser is not null && lastOldUser.Id != firstUser?.Id)
        {
            text.AppendLine($"Last request in this part: {ContextText.Clip(ContextText.MessageText(lastOldUser.Payload), 400)}");
        }

        AppendMachines(text, old);
        AppendActivity(text, old);
        return text.ToString().TrimEnd();
    }

    private static void AppendMachines(StringBuilder text, List<FleetContextEvent> old)
    {
        string[] routes = old.Where(e => e.Kind == FleetContextEventKind.Route && e.Node is not null).Select(e => e.Node!).ToArray();
        if (routes.Length > 0)
        {
            text.AppendLine("Machines used: " + string.Join(", ", routes.GroupBy(n => n).Select(g => $"{g.Key} x{g.Count()}")));
        }
    }

    private static void AppendActivity(StringBuilder text, List<FleetContextEvent> old)
    {
        text.AppendLine("What happened (tool calls, checks, errors, files):");
        int lines = 0;
        foreach (FleetContextEvent e in old)
        {
            if (e.Kind is FleetContextEventKind.ToolCall or FleetContextEventKind.Verification or FleetContextEventKind.Error
                or FleetContextEventKind.ArtifactPublished or FleetContextEventKind.ArtifactDiverged or FleetContextEventKind.PlanTransition)
            {
                if (lines++ < MaxLines)
                {
                    text.AppendLine($"- {ContextText.Describe(e)}");
                }
            }
        }

        if (lines > MaxLines)
        {
            text.AppendLine($"- ... and {lines - MaxLines} more (all kept in the record).");
        }
    }

    private static bool IsUserRequest(FleetContextEvent e) =>
        e.Kind == FleetContextEventKind.Message && ContextText.Role(e.Payload) == "user";
}
