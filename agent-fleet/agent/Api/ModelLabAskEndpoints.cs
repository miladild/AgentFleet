using Microsoft.AspNetCore.Routing;

namespace AgentFleet;

/// <summary>The routes that put the same question to both models of a training job. Failures answer {"error": "..."} with their status code.</summary>
internal static class ModelLabAskEndpoints
{
    /// <summary>Maps the question routes under /api/model-lab/training.</summary>
    public static void Map(IEndpointRouteBuilder app, ModelLabAskService asks)
    {
        var group = app.MapGroup("/api/model-lab/training/{id}/ask");

        // The answers can take minutes, so this only starts the question; the page reads it again until it has ended.
        group.MapPost("", (string id, ModelLabAskRequest request, CancellationToken ct) =>
            ModelLabEndpoints.Guard(async () => Results.Json(await asks.StartAsync(id, request.Question, ct), statusCode: StatusCodes.Status202Accepted)));

        group.MapGet("", (string id) => ModelLabEndpoints.Guard(() => Results.Json(new { ask = asks.Read(id) })));
    }
}
