namespace AgentFleet;

/// <summary>The saved chats and the durable record behind them.</summary>
internal static class SessionEndpoints
{
    /// <summary>Maps the saved-chat routes: the chat list and each chat, its history, inspection, annotations and export.</summary>
    public static void Map(WebApplication app, FleetContextStore contextStore, FleetPlanStore planStore, FleetConfigStore fleetConfigStore)
    {
        MapSessionRoutes(app, contextStore, planStore);
        MapHistoryRoutes(app, contextStore, planStore, fleetConfigStore);
        MapInspectionRoutes(app, contextStore);
        MapAnnotationRoutes(app, contextStore);
        MapExportRoutes(app, contextStore);
    }

    // The visible chats: listing, reading, saving and deleting them.
    private static void MapSessionRoutes(WebApplication app, FleetContextStore contextStore, FleetPlanStore planStore)
    {
        var group = app.MapGroup("/api/sessions");
        // Sessions are the visible chats of the durable journal: the same record the AG-UI runs write
        // into, so a conversation started in one surface can be resumed in another.
        group.MapGet("", () => Results.Json(contextStore.ListSessions()));

        group.MapGet("/{id}", (string id) =>
        {
            SessionRecord? record = contextStore.GetSessionRecord(id);
            return record is null ? Results.NotFound() : Results.Json(record);
        });

        group.MapPut("/{id}", (string id, SessionUpsertRequest request) =>
        {
            try
            {
                return Results.Json(contextStore.UpsertMessages(id, request.Title, request.Messages, "session-api"));
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = exception.Message });
            }
        });

        // Deleting a chat that a plan runs in only removes it from the list: the plan's record must survive.
        group.MapDelete("/{id}", (string id) =>
            planStore.UsesContext(id)
                ? (contextStore.ClearMessages(id) ? Results.Ok() : Results.NotFound())
                : (contextStore.DeleteContext(id) ? Results.Ok() : Results.NotFound()));
    }

    // The record as a whole: its list, how big it is, and the cleanup that deletes old chats.
    private static void MapHistoryRoutes(WebApplication app, FleetContextStore contextStore, FleetPlanStore planStore, FleetConfigStore fleetConfigStore)
    {
        var group = app.MapGroup("/api/contexts");
        // The durable record itself: what an agent was handed, what happened, what is pinned.
        group.MapGet("", () => Results.Json(contextStore.ListContexts()));

        // How big the record is, and which chats a cleanup would delete (nothing is deleted here).
        group.MapGet("/storage", (int? olderThanDays) =>
        {
            int configured = fleetConfigStore.Current.History?.DeleteAfterDays ?? 0;
            int days = Math.Clamp(olderThanDays ?? configured, 0, FleetConfig.MaxHistoryDays);
            return Results.Json(new
            {
                storage = contextStore.Storage(),
                deleteAfterDays = configured,
                keepDeliveriesPerChat = ContextRetention.KeepDeliveriesPerContext,
                preview = ContextRetention.Run(contextStore, new ContextCleanupOptions(days, DryRun: true), planStore.UnfinishedContextIds(), DateTimeOffset.UtcNow)
            });
        });

        // Deletes the chats not used for the given number of days now, then shrinks the file.
        group.MapPost("/cleanup", (ContextCleanupRequest request) =>
        {
            if (request.OlderThanDays is < 1 or > FleetConfig.MaxHistoryDays)
            {
                return Results.BadRequest(new { error = $"olderThanDays must be between 1 and {FleetConfig.MaxHistoryDays}." });
            }

            ContextCleanupResult result = ContextRetention.Run(
                contextStore,
                new ContextCleanupOptions(request.OlderThanDays, DryRun: false, Shrink: true),
                planStore.UnfinishedContextIds(),
                DateTimeOffset.UtcNow);
            app.Logger.LogInformation(
                "History cleanup from the web UI: deleted {Chats} chat(s) not used for {Days} days, trimmed {Deliveries} delivered context block(s).",
                result.Chats.Count, request.OlderThanDays, result.DeliveriesTrimmed);
            return Results.Json(result);
        });
    }

    // Reading one chat's record: its summary, recent events, handoffs, artifacts, and what an agent would be handed.
    private static void MapInspectionRoutes(WebApplication app, FleetContextStore contextStore)
    {
        var group = app.MapGroup("/api/contexts");
        MapContextSummaryRoute(app, contextStore);
        MapContextEventsRoute(app, contextStore);

        // What each agent actually received: the assembled blocks the router handed to a model, newest last.
        group.MapGet("/{id}/deliveries", (string id, int? limit) =>
            contextStore.GetContext(id) is null
                ? Results.NotFound()
                : Results.Json(contextStore.EventsOfKinds(id, [FleetContextEventKind.ContextAssembled], limit ?? 20)));

        group.MapGet("/{id}/artifacts", (string id) =>
            contextStore.GetContext(id) is null
                ? Results.NotFound()
                : Results.Json(contextStore.VerifyArtifacts(id)));
    }

    private static void MapContextSummaryRoute(WebApplication app, FleetContextStore contextStore)
    {
        var group = app.MapGroup("/api/contexts");
        group.MapGet("/{id}", (string id, string? taskId) =>
        {
            if (contextStore.GetContext(id) is not { } summary)
            {
                return Results.NotFound();
            }

            return Results.Json(new FleetContextInspection(
                summary,
                contextStore.RecentEvents(id, 80).Where(e => e.Kind != FleetContextEventKind.ContextAssembled).ToList(),
                contextStore.ListHandoffs(id, 10),
                contextStore.LatestArtifacts(id, 100),
                contextStore.LatestCheckpoint(id),
                contextStore.LatestSummary(id),
                ContextAssembler.Assemble(contextStore, new ContextAssemblyRequest(id, taskId, MaxCharacters: 6000)),
                // Not just the latest events: a decision pinned a long time ago must still be listed (and unpinnable).
                contextStore.EventsOfKinds(id, [FleetContextEventKind.Decision], 100, pinnedOnly: true)));
        });
    }

    // kind may list several ("route,assistant-output"), so a caller can leave out the tool results that hold whole files.
    private static void MapContextEventsRoute(WebApplication app, FleetContextStore contextStore)
    {
        var group = app.MapGroup("/api/contexts");
        group.MapGet("/{id}/events", (string id, int? limit, string? kind, long? afterEventId) =>
            contextStore.GetContext(id) is null
                ? Results.NotFound()
                : afterEventId is >= 0
                    ? EventsAfter(contextStore, id, afterEventId.Value, limit, kind)
                    : EventsLatest(contextStore, id, limit, kind));
    }

    private static IResult EventsAfter(FleetContextStore contextStore, string id, long afterEventId, int? limit, string? kind)
    {
        IReadOnlyList<FleetContextEvent> events = contextStore.AllEvents(id, afterEventId, Math.Clamp(limit ?? 1000, 1, 1000));
        if (kind is not { Length: > 0 })
        {
            return Results.Json(events);
        }

        HashSet<string> kinds = SplitKinds(kind).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Results.Json(events.Where(contextEvent => kinds.Contains(contextEvent.Kind)).ToArray());
    }

    private static IResult EventsLatest(FleetContextStore contextStore, string id, int? limit, string? kind) =>
        Results.Json(kind is { Length: > 0 }
            ? contextStore.EventsOfKinds(id, SplitKinds(kind), limit ?? 100)
            : contextStore.RecentEvents(id, limit ?? 100));

    private static string[] SplitKinds(string kinds) =>
        kinds.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    // Notes added to a chat: pinned decisions and constraints, answer feedback, pinning, and compacting old history.
    private static void MapAnnotationRoutes(WebApplication app, FleetContextStore contextStore)
    {
        var group = app.MapGroup("/api/contexts");
        MapDecisionRoute(app, contextStore);
        MapFeedbackRoutes(app, contextStore);

        group.MapPost("/{id}/events/{eventId:long}/pin", (string id, long eventId, bool? pinned) =>
            contextStore.PinEvent(id, eventId, pinned ?? true) ? Results.Ok() : Results.NotFound());

        group.MapPost("/{id}/compact", (string id) =>
        {
            if (contextStore.GetContext(id) is null)
            {
                return Results.NotFound();
            }

            FleetContextSummaryRecord? summary = ContextCompactor.Compact(contextStore, id);
            return summary is null
                ? Results.Json(new { compacted = false, message = "There is not enough older history to summarise yet." })
                : Results.Json(new { compacted = true, summary });
        });
    }

    private static void MapDecisionRoute(WebApplication app, FleetContextStore contextStore)
    {
        var group = app.MapGroup("/api/contexts");
        group.MapPost("/{id}/decisions", (string id, ContextDecisionRequest request) =>
        {
            if (contextStore.GetContext(id) is null)
            {
                return Results.NotFound();
            }

            if (string.IsNullOrWhiteSpace(request.Text))
            {
                return Results.BadRequest(new { error = "text is required." });
            }

            string category = string.Equals(request.Category?.Trim(), "constraint", StringComparison.OrdinalIgnoreCase) ? "constraint" : "decision";
            long eventId = contextStore.AppendEvent(
                id,
                FleetContextEventKind.Decision,
                new { text = ContextText.Clip(request.Text, 600), reason = string.IsNullOrWhiteSpace(request.Reason) ? null : ContextText.Clip(request.Reason, 400), category },
                new FleetEventAttribution(Actor: "user", Agent: "api", Pinned: true));
            return Results.Json(new { eventId });
        });
    }

    // A thumbs up or down on an answer in the chat, kept with the machine that gave it, so the Machines tab can show
    // which models answer well.
    private static void MapFeedbackRoutes(WebApplication app, FleetContextStore contextStore)
    {
        var group = app.MapGroup("/api/contexts");
        group.MapPost("/{id}/feedback", (string id, ContextFeedbackRequest request) =>
        {
            if (contextStore.GetContext(id) is null)
            {
                return Results.NotFound();
            }

            if (request.Rating is not ("up" or "down"))
            {
                return Results.BadRequest(new { error = "rating must be up or down." });
            }

            string? node = contextStore.EventsOfKinds(id, [FleetContextEventKind.Route], 1).LastOrDefault()?.Node;
            long eventId = contextStore.AppendEvent(
                id,
                FleetContextEventKind.Feedback,
                new { rating = request.Rating, messageId = ContextText.Clip(request.MessageId ?? string.Empty, 100), excerpt = ContextText.Clip(request.Excerpt ?? string.Empty, 300) },
                new FleetEventAttribution(Actor: "user", Agent: "web-ui", Node: node));
            app.Logger.LogInformation("Feedback {Rating} on an answer from {Node}.", request.Rating, node ?? "an unknown machine");
            return Results.Json(new { eventId, node });
        });

        app.MapGet("/api/feedback", () => Results.Json(contextStore.FeedbackByNode()));
    }

    // A plain JSON export of the whole record, for backup or moving a conversation elsewhere.
    private static void MapExportRoutes(WebApplication app, FleetContextStore contextStore)
    {
        var group = app.MapGroup("/api/contexts");
        group.MapGet("/{id}/export", (string id) =>
        {
            if (contextStore.GetContext(id) is not { } summary)
            {
                return Results.NotFound();
            }

            return Results.Json(new
            {
                context = summary,
                session = contextStore.GetSessionRecord(id),
                tasks = contextStore.ListTasks(id),
                events = contextStore.AllEvents(id),
                handoffs = contextStore.ListHandoffs(id, 100),
                artifacts = contextStore.ListArtifacts(id, 500),
                summary = contextStore.LatestSummary(id)
            });
        });
    }
}
