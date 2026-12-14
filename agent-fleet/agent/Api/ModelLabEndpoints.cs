using Microsoft.AspNetCore.Routing;

namespace AgentFleet;

/// <summary>The model lab routes: text machines, their models, an installed model's settings, and the settings variants.</summary>
internal static class ModelLabEndpoints
{
    /// <summary>Maps the model lab routes under /api/model-lab. Every failure answers {"error": "..."} with its status code.</summary>
    public static void Map(IEndpointRouteBuilder app, ModelLabService service)
    {
        var group = app.MapGroup("/api/model-lab");

        group.MapGet("/machines", () => Guard(() => Results.Json(new { machines = service.Machines() })));

        group.MapGet("/models", (string? node, CancellationToken ct) =>
            Guard(async () => Results.Json(new { models = await service.ModelsAsync(node, ct) })));

        group.MapGet("/base", (string? node, string? model, CancellationToken ct) =>
            Guard(async () => Results.Json(await service.BaseAsync(node, model, ct))));

        group.MapGet("/variants", () => Guard(() => Results.Json(new { variants = service.Variants() })));

        group.MapPost("/variants", (ModelLabVariantRequest request, CancellationToken ct) =>
            Guard(async () => Results.Json(await service.CreateAsync(request, ct), statusCode: StatusCodes.Status201Created)));

        group.MapDelete("/variants/{id}", (string id, CancellationToken ct) =>
            Guard(async () =>
            {
                await service.DeleteAsync(id, ct);
                return Results.NoContent();
            }));
    }

    /// <summary>Runs a model lab action and turns its failure into the status code and the message it answers with.</summary>
    internal static async Task<IResult> Guard(Func<Task<IResult>> action)
    {
        try
        {
            return await action();
        }
        catch (ModelLabException exception)
        {
            return Results.Json(new { error = exception.Message }, statusCode: StatusOf(exception.Failure));
        }
    }

    /// <summary>Runs a synchronous model lab action and turns its failure into the status code and the message it answers with.</summary>
    internal static IResult Guard(Func<IResult> action)
    {
        try
        {
            return action();
        }
        catch (ModelLabException exception)
        {
            return Results.Json(new { error = exception.Message }, statusCode: StatusOf(exception.Failure));
        }
    }

    private static int StatusOf(ModelLabFailure failure) => failure switch
    {
        ModelLabFailure.Invalid => StatusCodes.Status400BadRequest,
        ModelLabFailure.NotFound => StatusCodes.Status404NotFound,
        ModelLabFailure.Conflict => StatusCodes.Status409Conflict,
        ModelLabFailure.TooLarge => StatusCodes.Status413PayloadTooLarge,
        _ => StatusCodes.Status502BadGateway,
    };
}
