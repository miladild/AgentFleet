namespace AgentFleet;

/// <summary>One chat a cleanup deleted, or would delete.</summary>
internal sealed record ContextCleanupItem(string Id, string Title, DateTimeOffset LastActivityUtc, int MessageCount);

/// <summary>What a cleanup did, or with <see cref="DryRun"/> what it would do.</summary>
internal sealed record ContextCleanupResult(
    bool DryRun,
    int? OlderThanDays,
    IReadOnlyList<ContextCleanupItem> Chats,
    int KeptForPlans,
    int DeliveriesTrimmed,
    long BytesBefore,
    long BytesAfter);

/// <summary>
/// Keeps the durable record from growing forever. Two rules:
/// <list type="number">
/// <item>Always: each chat keeps only its newest delivered context blocks. There is one per model call and they
/// are the bulkiest thing in the record, but they are only a copy of what a model was handed.</item>
/// <item>When history.deleteAfterDays is set: a chat in which nothing has happened for that long is deleted
/// with its whole record. A chat an unfinished plan runs in is kept, since the plan still needs it.</item>
/// </list>
/// </summary>
internal static class ContextRetention
{
    /// <summary>How many of each chat's newest delivered context blocks survive a cleanup; older ones are trimmed.</summary>
    public const int KeepDeliveriesPerContext = 30;

    /// <summary>
    /// Runs one cleanup pass. Deletes idle chats when the retention period is set, trims old delivered context blocks,
    /// and shrinks the database file when asked. A dry run only reports what would go.
    /// </summary>
    public static ContextCleanupResult Run(
        FleetContextStore store,
        ContextCleanupOptions options,
        IReadOnlySet<string> unfinishedPlanContexts,
        DateTimeOffset now)
    {
        (int? olderThanDays, bool dryRun, bool shrink) = options;
        long before = store.Storage().Bytes;
        (List<ContextCleanupItem> chats, int keptForPlans) = SelectIdleChats(store, olderThanDays, unfinishedPlanContexts, now);
        if (dryRun)
        {
            return new ContextCleanupResult(true, olderThanDays, chats, keptForPlans, 0, before, before);
        }

        if (chats.Count > 0)
        {
            store.DeleteContexts(chats.Select(chat => chat.Id).ToList());
        }

        int trimmed = store.TrimDeliveries(KeepDeliveriesPerContext);
        if (shrink && (chats.Count > 0 || trimmed > 0))
        {
            store.Shrink();
        }

        return new ContextCleanupResult(false, olderThanDays, chats, keptForPlans, trimmed, before, store.Storage().Bytes);
    }

    // Chats with nothing new for the retention period. One an unfinished plan still runs in is counted, not returned.
    private static (List<ContextCleanupItem> Chats, int KeptForPlans) SelectIdleChats(
        FleetContextStore store,
        int? olderThanDays,
        IReadOnlySet<string> unfinishedPlanContexts,
        DateTimeOffset now)
    {
        var chats = new List<ContextCleanupItem>();
        int keptForPlans = 0;
        if (olderThanDays is int days && days > 0)
        {
            foreach (FleetContextSummary context in store.ContextsIdleSince(now.AddDays(-days)))
            {
                if (unfinishedPlanContexts.Contains(context.Id))
                {
                    keptForPlans++;
                    continue;
                }

                chats.Add(new ContextCleanupItem(context.Id, context.Title, context.UpdatedAtUtc, context.MessageCount));
            }
        }

        return (chats, keptForPlans);
    }
}

/// <summary>
/// Runs <see cref="ContextRetention"/> a few minutes after startup and then every six hours, with the setting
/// read fresh each time so a change in the Config panel applies without a restart.
/// </summary>
internal sealed class ContextRetentionService(
    FleetContextStore store,
    Func<int?> deleteAfterDays,
    Func<IReadOnlySet<string>> unfinishedContextIds,
    ILogger<ContextRetentionService> logger) : BackgroundService
{
    private static readonly TimeSpan FirstRun = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Interval = TimeSpan.FromHours(6);

    /// <summary>The background loop: waits a few minutes after startup, then runs a cleanup every six hours until stopped.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(FirstRun, stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                RunOnce();
                await Task.Delay(Interval, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>
    /// Runs one cleanup pass with the current retention setting. Returns null after logging a storage failure, so the
    /// next interval can try again.
    /// </summary>
    internal ContextCleanupResult? RunOnce()
    {
        try
        {
            int? days = deleteAfterDays();
            ContextCleanupResult result = ContextRetention.Run(store, new ContextCleanupOptions(days, DryRun: false), unfinishedContextIds(), DateTimeOffset.UtcNow);
            if (result.Chats.Count > 0 || result.DeliveriesTrimmed > 0)
            {
                logger.LogInformation(
                    "History cleanup: deleted {Chats} chat(s) not used for {Days} days, kept {Kept} for unfinished plans, trimmed {Deliveries} old delivered context block(s).",
                    result.Chats.Count, days ?? 0, result.KeptForPlans, result.DeliveriesTrimmed);
            }

            return result;
        }
        catch (Exception exception) when (exception is Microsoft.Data.Sqlite.SqliteException or IOException)
        {
            logger.LogWarning(exception, "History cleanup failed; it will try again in {Hours} hours.", Interval.TotalHours);
            return null;
        }
    }
}
