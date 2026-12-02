namespace AgentFleet;

/// <summary>Chat tool calls waiting for the user to approve them.</summary>
internal static class ApprovalEndpoints
{
    public static void Map(WebApplication app, ChatApprovals chatApprovals)
    {
        // Chat tool calls waiting for the user (see ChatApprovals). The list is what to decide from; approve or reject answers one
        // call, and the chat that made it carries on. A call that was already answered, or timed out, is not found.
        app.MapGet("/api/approvals", () => Results.Json(chatApprovals.Pending().Select(item => new
        {
            id = item.Id,
            contextId = item.ContextId,
            tool = item.Tool,
            arguments = item.Arguments,
            requestedAtUtc = item.Window.RequestedAtUtc,
            expiresAtUtc = item.Window.ExpiresAtUtc,
            secondsLeft = item.SecondsLeft(DateTimeOffset.UtcNow)
        })));

        app.MapPost("/api/approvals/{id}/approve", (string id) =>
            chatApprovals.Decide(id, approve: true) ? Results.Json(new { decided = true }) : Results.NotFound());

        app.MapPost("/api/approvals/{id}/reject", (string id) =>
            chatApprovals.Decide(id, approve: false) ? Results.Json(new { decided = true }) : Results.NotFound());
    }
}
