using Microsoft.AspNetCore.Routing;

namespace AgentFleet;

/// <summary>The model lab's training routes: the bases and environment check, and the jobs. Failures answer {"error": "..."} with their status code.</summary>
internal static class ModelLabTrainingEndpoints
{
    /// <summary>Maps the training routes under /api/model-lab.</summary>
    public static void Map(IEndpointRouteBuilder app, ModelLabTrainingService training)
    {
        var group = app.MapGroup("/api/model-lab");

        // ?refresh=true asks WSL again now instead of using the environment check kept for 60 seconds.
        group.MapGet("/training/bases", (bool? refresh, CancellationToken ct) =>
            ModelLabEndpoints.Guard(async () => Results.Json(await training.BasesAsync(ct, refresh == true))));

        group.MapPost("/training", (ModelLabTrainingRequest request, CancellationToken ct) =>
            ModelLabEndpoints.Guard(async () => Results.Json(await training.StartAsync(request, ct), statusCode: StatusCodes.Status202Accepted)));

        // Everything that stands in the way of that start, at once. It takes the same body and starts nothing.
        group.MapPost("/training/ready", (ModelLabTrainingRequest request, CancellationToken ct) =>
            ModelLabEndpoints.Guard(async () => Results.Json(await training.ReadyAsync(request, ct))));

        group.MapGet("/training", () => ModelLabEndpoints.Guard(() => Results.Json(new { jobs = training.List() })));

        group.MapGet("/training/{id}", (string id) => ModelLabEndpoints.Guard(() => Results.Json(training.Get(id))));

        group.MapPost("/training/{id}/stop", (string id, CancellationToken ct) =>
            ModelLabEndpoints.Guard(async () => Results.Json(await training.StopAsync(id, ct))));

        // Adds the finished models of an ended job that Ollama did not take before. It goes on in the background, like a start.
        group.MapPost("/training/{id}/register", (string id, CancellationToken ct) =>
            ModelLabEndpoints.Guard(async () => Results.Json(await training.RegisterAsync(id, ct), statusCode: StatusCodes.Status202Accepted)));

        group.MapDelete("/training/{id}", (string id, CancellationToken ct) =>
            ModelLabEndpoints.Guard(async () =>
            {
                await training.DeleteAsync(id, ct);
                return Results.NoContent();
            }));
    }
}
