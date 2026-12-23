using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AgentFleet;

/// <summary>What a confirmation is asked for. Any other field in the request is refused.</summary>
internal sealed record EngineConfirmRequest(string? Machine, string? Engine, string? Action);

/// <summary>What is started, with its confirmation. Any other field in the request is refused.</summary>
internal sealed record EngineJobRequest(string? Machine, string? Engine, string? Action, string? Token);

/// <summary>
/// The engine routes. Reading is open to whoever may use the backend (RequestGuard stands in front of the app); the calls that
/// change something are answered only when they come from this computer.
/// </summary>
internal static class EngineInstallEndpoints
{
    private static readonly JsonSerializerOptions Strict = new(JsonSerializerDefaults.Web) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };

    /// <summary>Maps the engine list, the confirmation, and the job routes.</summary>
    public static void Map(IEndpointRouteBuilder app, EngineInstallService engines, ILogger logger)
    {
        RouteGroupBuilder group = app.MapGroup("/api/engines");
        group.MapGet("", async (CancellationToken cancellationToken) => Results.Json(await engines.ListAsync(cancellationToken)));
        group.MapGet("/jobs", () => Results.Json(new { jobs = engines.Jobs() }));

        group.MapPost("/confirm", (HttpContext context, CancellationToken cancellationToken) => AnswerAsync(context, logger, async () =>
        {
            EngineConfirmRequest request = await ReadAsync<EngineConfirmRequest>(context, cancellationToken);
            return Results.Json(await engines.ConfirmAsync(request.Machine, request.Engine, request.Action, cancellationToken));
        }));

        group.MapPost("/jobs", (HttpContext context, CancellationToken cancellationToken) => AnswerAsync(context, logger, async () =>
        {
            EngineJobRequest request = await ReadAsync<EngineJobRequest>(context, cancellationToken);
            string id = engines.Start(request.Machine, request.Engine, request.Action, request.Token);
            return Results.Json(new { id }, statusCode: StatusCodes.Status202Accepted);
        }));

        group.MapPost("/jobs/{id}/cancel", (string id, HttpContext context) => AnswerAsync(context, logger, () =>
        {
            engines.Cancel(id);
            return Task.FromResult(Results.Json(new { id }, statusCode: StatusCodes.Status202Accepted));
        }));
    }

    private static async Task<IResult> AnswerAsync(HttpContext context, ILogger logger, Func<Task<IResult>> action)
    {
        try
        {
            if (!IsFromThisComputer(context))
            {
                logger.LogWarning("An engine request from {Address} was refused: only this computer may send it.", context.Connection.RemoteIpAddress);
                throw new EngineInstallException("Engines can only be installed or removed from the computer the fleet runs on.", StatusCodes.Status403Forbidden);
            }

            return await action();
        }
        catch (EngineInstallException exception)
        {
            return Results.Json(new { error = exception.Message }, statusCode: exception.Status);
        }
    }

    /// <summary>
    /// True when the connection comes from this computer and no proxy says it passes on a request from another one. The header can
    /// only make the answer stricter: a sender can leave it out, so it is no proof.
    /// </summary>
    internal static bool IsFromThisComputer(HttpContext context) =>
        context.Connection.RemoteIpAddress is { } address && IPAddress.IsLoopback(address) &&
        !context.Request.Headers.ContainsKey("Forwarded") &&
        context.Request.Headers["X-Forwarded-For"]
            .SelectMany(value => (value ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            .All(value => IPAddress.TryParse(value, out IPAddress? origin) && IPAddress.IsLoopback(origin));

    private static async Task<T> ReadAsync<T>(HttpContext context, CancellationToken cancellationToken) where T : class
    {
        try
        {
            if (context.Request.HasJsonContentType() && await context.Request.ReadFromJsonAsync<T>(Strict, cancellationToken) is { } body)
            {
                return body;
            }
        }
        catch (JsonException)
        {
            // Answered below, like a missing body.
        }

        throw new EngineInstallException("Send only the machine, the engine, the action and, to start it, the confirmation token.", StatusCodes.Status400BadRequest);
    }
}
