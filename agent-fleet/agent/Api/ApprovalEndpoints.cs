namespace AgentFleet;

/// <summary>Chat tool calls waiting for the user to approve them.</summary>
internal static class ApprovalEndpoints
{
    /// <summary>Maps the approval routes: listing the calls that wait for the user, and approving or rejecting one.</summary>
    public static void Map(WebApplication app, ChatApprovals chatApprovals)
    {
        var group = app.MapGroup("/api/approvals");
        // Chat tool calls waiting for the user (see ChatApprovals). The list is what to decide from; approve or reject answers one
        // call, and the chat that made it carries on. A call that was already answered, or timed out, is not found.
        group.MapGet("", () => Results.Json(chatApprovals.Pending().Select(item => new
        {
            id = item.Id,
            contextId = item.ContextId,
            tool = item.Tool,
            arguments = item.Arguments,
            requestedAtUtc = item.Window.RequestedAtUtc,
            expiresAtUtc = item.Window.ExpiresAtUtc,
            secondsLeft = item.SecondsLeft(DateTimeOffset.UtcNow)
        })));

        group.MapPost("/{id}/approve", (string id) =>
            chatApprovals.Decide(id, approve: true) ? Results.Json(new { decided = true }) : Results.NotFound());

        group.MapPost("/{id}/reject", (string id) =>
            chatApprovals.Decide(id, approve: false) ? Results.Json(new { decided = true }) : Results.NotFound());
    }
}
