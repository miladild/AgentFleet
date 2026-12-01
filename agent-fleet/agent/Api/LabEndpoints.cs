namespace AgentFleet;

/// <summary>The lab: context-fit measurements, the weekly run, scorecards and imported benchmark counts.</summary>
internal static class LabEndpoints
{
    public static void Map(WebApplication app, FitProbeService fitProbeService, WeeklyFitProbeService weeklyFitProbe, FleetPlanStore planStore, BenchResultStore benchResults)
    {
        MapFitRoutes(app, fitProbeService);

        // The weekly fit measurement: its settings, its next window, its last complete run, and each machine it covers.
        app.MapGet("/api/lab/weekly", () => Results.Json(weeklyFitProbe.Status()));

        app.MapGet("/api/lab/scorecards", (int? days) =>
        {
            if (!ModelScorecards.TrySinceUtc(days, DateTimeOffset.UtcNow, out DateTimeOffset sinceUtc))
            {
                return Results.BadRequest(new { error = "days must be between 1 and 90." });
            }

            return Results.Json(ModelScorecards.Build(planStore.ListRecords(), sinceUtc));
        });

        MapResultRoutes(app, benchResults);
    }

    private static void MapFitRoutes(WebApplication app, FitProbeService fitProbeService)
    {
        app.MapPost("/api/lab/fit", (FitProbeRequest request) =>
        {
            FitProbeStartResult result = fitProbeService.Start(request.Node, request.Force, request.ConfirmHub);
            return result.Job is null
                ? Results.Conflict(new { reason = result.Reason, needsConfirmation = result.NeedsConfirmation })
                : Results.Json(new { id = result.Job.Id }, statusCode: StatusCodes.Status202Accepted);
        });

        app.MapGet("/api/lab/fit", () => Results.Json(fitProbeService.List()));

        app.MapPost("/api/lab/fit/{id}/cancel", (string id) =>
            fitProbeService.Cancel(id) ? Results.Ok() : Results.NotFound());

        app.MapGet("/api/lab/fit/latest", async (string node, CancellationToken cancellationToken) =>
        {
            FitProbeLatestResult? latest = await fitProbeService.LatestAsync(node, cancellationToken);
            return latest is null ? Results.NotFound() : Results.Json(latest);
        });
    }

    private static void MapResultRoutes(WebApplication app, BenchResultStore benchResults)
    {
        // The import answers 413 or 400 with a reason when the body cannot be an import. Counts only, never a ranking.
        app.MapPost("/api/lab/results/import", async (HttpRequest request, CancellationToken cancellationToken) =>
        {
            try
            {
                return Results.Json(await benchResults.ImportAsync(request.Body, DateTimeOffset.UtcNow, cancellationToken));
            }
            catch (BenchImportRefusedException refused)
            {
                return Results.Json(new { error = refused.Message }, statusCode: refused.StatusCode);
            }
        });

        app.MapGet("/api/lab/models", (int? days) =>
        {
            if (!BenchResultStore.IsValidDays(days))
            {
                return Results.BadRequest(new { error = $"days must be between 1 and {BenchResultStore.MaximumDays}." });
            }

            return Results.Json(benchResults.Models(days, DateTimeOffset.UtcNow));
        });

        app.MapDelete("/api/lab/results/{importId}", (string importId) =>
        {
            int? removed = benchResults.Delete(importId);
            return removed is null ? Results.NotFound() : Results.Json(new { removed });
        });
    }
}
