using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;

namespace AgentFleet;

/// <summary>
/// Answers an unhandled exception from any endpoint with HTTP 500 and a short JSON body, <c>{ "error": "..." }</c>, the shape the
/// other endpoints use for their errors. The exception is logged here; its text and stack trace never go back to the caller.
/// </summary>
internal sealed class FleetExceptionHandler(ILogger<FleetExceptionHandler> logger) : IExceptionHandler
{
    /// <summary>The message the caller sees for any unhandled error. It names no cause.</summary>
    public const string GenericMessage = "The fleet hit an internal error. The backend log has the details.";

    /// <summary>
    /// The fallback the middleware needs when no handler answers. It runs only for a request that went away, where nothing can be
    /// written anyway, so it sets the status and no body.
    /// </summary>
    public static void Fallback(IApplicationBuilder errorApp) =>
        errorApp.Run(context =>
        {
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            return Task.CompletedTask;
        });

    /// <summary>
    /// Logs the exception and writes the 500 body. Returns false, leaving the exception to the framework as it was before this
    /// handler existed, when the caller has already gone away or the response has already started.
    /// </summary>
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (httpContext.Response.HasStarted || httpContext.RequestAborted.IsCancellationRequested)
        {
            return false;
        }

        logger.LogError(exception, "Unhandled error on {Method} {Path}.", httpContext.Request.Method, httpContext.Request.Path);
        httpContext.Response.StatusCode = StatusCodes.Status500InternalServerError;
        await httpContext.Response.WriteAsJsonAsync(new { error = GenericMessage }, cancellationToken);
        return true;
    }
}
