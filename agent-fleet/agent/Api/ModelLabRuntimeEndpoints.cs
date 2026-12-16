using Microsoft.AspNetCore.Routing;

namespace AgentFleet;

/// <summary>
/// The training environment's update routes: check for releases, update, stop, and roll back. Each one is an explicit action of the
/// person; nothing here is polled except the update's own record. Failures answer {"error": "..."} with their status code.
/// </summary>
internal static class ModelLabRuntimeEndpoints
{
    /// <summary>Maps the update routes under /api/model-lab.</summary>
    public static void Map(IEndpointRouteBuilder app, ModelLabRuntimeUpdateService update)
    {
        var group = app.MapGroup("/api/model-lab");

        group.MapPost("/training/runtime/check", (CancellationToken ct) =>
            ModelLabEndpoints.Guard(async () => Results.Json(await update.CheckAsync(ct))));

        group.MapGet("/training/runtime/update", () =>
            ModelLabEndpoints.Guard(() => Results.Json(new { update = update.Latest() })));

        group.MapPost("/training/runtime/update", (RuntimeUpdateRequest request, CancellationToken ct) =>
            ModelLabEndpoints.Guard(async () => Results.Json(await update.StartAsync(request, ct), statusCode: StatusCodes.Status202Accepted)));

        group.MapPost("/training/runtime/update/stop", (CancellationToken ct) =>
            ModelLabEndpoints.Guard(async () => Results.Json(await update.StopAsync(ct))));

        group.MapPost("/training/runtime/rollback", (CancellationToken ct) =>
            ModelLabEndpoints.Guard(async () => Results.Json(new { version = await update.RollbackAsync(ct) })));
    }
}
