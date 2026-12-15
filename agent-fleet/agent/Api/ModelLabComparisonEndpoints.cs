using Microsoft.AspNetCore.Routing;

namespace AgentFleet;

/// <summary>The model lab's comparison routes: the source folder setting, the task list, and the comparisons.</summary>
internal static class ModelLabComparisonEndpoints
{
    /// <summary>Maps the comparison routes under /api/model-lab. Failures answer {"error": "..."} with their status code.</summary>
    public static void Map(IEndpointRouteBuilder app, ModelLabComparisonService comparisons, ModelLabSource source)
    {
        var group = app.MapGroup("/api/model-lab");

        group.MapGet("/settings", () => ModelLabEndpoints.Guard(() => Results.Json(source.Read())));

        group.MapPut("/settings", (ModelLabSourceRequest request) =>
            ModelLabEndpoints.Guard(() => Results.Json(source.Save(request.SourceDir))));

        group.MapGet("/tasks", () => ModelLabEndpoints.Guard(() => Results.Json(new { tasks = source.TaskIds() })));

        // Whether a lab job or a plan holds the machines now, with the reason a refused start would give.
        group.MapGet("/status", () => ModelLabEndpoints.Guard(() => Results.Json(comparisons.Status())));

        group.MapPost("/comparisons", (ModelLabComparisonRequest request, CancellationToken ct) =>
            ModelLabEndpoints.Guard(async () => Results.Json(await comparisons.StartAsync(request, ct), statusCode: StatusCodes.Status202Accepted)));

        group.MapGet("/comparisons", () => ModelLabEndpoints.Guard(() => Results.Json(new { comparisons = comparisons.List() })));

        group.MapGet("/comparisons/{id}", (string id) => ModelLabEndpoints.Guard(() => Results.Json(comparisons.Get(id))));

        group.MapPost("/comparisons/{id}/stop", (string id) => ModelLabEndpoints.Guard(() => Results.Json(comparisons.Stop(id))));
    }
}
