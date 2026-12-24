using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace AgentFleet;

/// <summary>The training dataset routes under /api/model-lab/datasets: preview, save, list, example lengths and delete.</summary>
internal static class ModelLabDatasetEndpoints
{
    /// <summary>
    /// The largest request body these routes accept. A 20 MB file sent as JSON text can be about twice its size once quotes and
    /// line breaks are escaped, so the route limit is above the file limit; the file limit itself is checked by the service.
    /// </summary>
    public const int MaxRequestBodyBytes = 64 * 1024 * 1024;

    /// <summary>Maps the dataset routes. Every failure answers {"error": "..."} with its status code.</summary>
    public static void Map(IEndpointRouteBuilder app, ModelLabDatasetService service)
    {
        var group = app.MapGroup("/api/model-lab/datasets").WithMetadata(new RequestSizeLimitAttribute(MaxRequestBodyBytes));

        group.MapPost("/preview", (DatasetPreviewRequest request) =>
            ModelLabEndpoints.Guard(() => Results.Json(service.Preview(request))));

        group.MapPost("", (DatasetCreateRequest request) =>
            ModelLabEndpoints.Guard(() => Results.Json(service.Create(request), statusCode: StatusCodes.Status201Created)));

        group.MapGet("", () => ModelLabEndpoints.Guard(() => Results.Json(new { datasets = service.List() })));

        group.MapGet("/{id}/lengths", (string id, CancellationToken ct) =>
            ModelLabEndpoints.Guard(async () => Results.Json(await service.LengthsAsync(id, ct))));

        group.MapDelete("/{id}", (string id) =>
            ModelLabEndpoints.Guard(() =>
            {
                service.Delete(id);
                return Results.NoContent();
            }));
    }
}
