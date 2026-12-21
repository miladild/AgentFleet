using System.Text.Json;

namespace AgentFleet;

/// <summary>Plans: reading them, approving, steering a run and taking a plan written outside the fleet.</summary>
internal static partial class PlanEndpoints
{
    /// <summary>Maps the plan routes, grouped by what they do: reading, choosing machines, export, approval and decisions, submission and stop.</summary>
    public static void Map(WebApplication app, PlanEndpointServices services)
    {
        FleetPlanStore planStore = services.PlanStore;
        PlanRunner planRunner = services.PlanRunner;
        MapReadRoutes(app, planStore);
        MapMachineRoutes(app, planStore, services.Options);
        MapExportRoutes(app, planStore);
        MapApprovalRoutes(app, planStore, planRunner);
        MapSubmitRoute(app, services.Submission);
        MapStopRoute(app, planStore, planRunner);
    }

    // Reading the saved plans, one at a time or as a list.
    private static void MapReadRoutes(WebApplication app, FleetPlanStore planStore)
    {
        var group = app.MapGroup("/api/plans");
        // Newest first; a limit keeps only that many.
        group.MapGet("", (int? limit) => Results.Json(limit is > 0 ? planStore.List().Take(limit.Value) : planStore.List()));

        group.MapGet("/{id}", (string id, string? seen, HttpResponse response) =>
            planStore.Get(id) is { } plan ? Results.Json(WithoutSeenRunLog(plan, seen, response)) : Results.NotFound());
    }

    /// <summary>The response header that says the run log was left out because the caller already holds it.</summary>
    internal const string RunLogUnchangedHeader = "x-run-log-unchanged";

    // A caller that says which run log it holds is not sent it again while it has not changed.
    private static PlanRecord WithoutSeenRunLog(PlanRecord plan, string? seen, HttpResponse response)
    {
        if (seen is null || seen != RunLogMark(plan.Events))
        {
            return plan;
        }

        response.Headers[RunLogUnchangedHeader] = "1";
        return plan with { Events = null };
    }

    /// <summary>
    /// The same mark the web page makes of a run log it has read: it changes when an entry is added or the oldest are trimmed
    /// off. The times are written as they are in the plan's answer.
    /// </summary>
    internal static string RunLogMark(IReadOnlyList<PlanRunEvent>? events)
    {
        if (events is not { Count: > 0 })
        {
            return "0|||";
        }

        static string Written(DateTimeOffset at) => JsonSerializer.SerializeToElement(at).GetString()!;
        PlanRunEvent last = events[^1];
        return $"{events.Count}|{Written(events[0].AtUtc)}|{Written(last.AtUtc)}|{last.Kind}";
    }

    // Choosing which configured worker runs a step.
    private static void MapMachineRoutes(WebApplication app, FleetPlanStore planStore, FleetOptions fleetOptions)
    {
        var group = app.MapGroup("/api/plans");
        group.MapPost("/{id}/machine", (string id, StepMachineRequest request) =>
        {
            if (planStore.Get(id) is null)
            {
                return Results.NotFound();
            }

            (string? machine, IResult? failure) = ChooseWorker(planStore, fleetOptions, id, request);
            if (failure is not null)
            {
                return failure;
            }

            PlanRecord? updated = planStore.SelectMachine(id, request.StepId, machine, out string? error);
            if (updated is null)
            {
                return Results.NotFound();
            }

            if (error is not null)
            {
                return error == "That step no longer exists." ? Results.NotFound() : Results.Conflict(new { error });
            }

            return Results.Json(updated);
        });
    }

    // The worker the request names, when it may run the step: a worker with its own workspace, on the step's tier.
    // Without a name the step keeps the automatic choice (no machine and no failure).
    private static (string? Machine, IResult? Failure) ChooseWorker(FleetPlanStore planStore, FleetOptions fleetOptions, string id, StepMachineRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Machine))
        {
            return (null, null);
        }

        FleetNodeDefinition? node = fleetOptions.Nodes.FirstOrDefault(candidate =>
            !candidate.Vision && !candidate.Fallback && candidate.Workspace is not null &&
            string.Equals(candidate.Name, request.Machine.Trim(), StringComparison.OrdinalIgnoreCase));
        if (node is null)
        {
            return (null, Results.BadRequest(new { error = "Choose a configured worker with its own workspace; hub and vision machines cannot own plan workspaces." }));
        }

        PlanStep? selectedStep = planStore.Get(id)?.Steps.FirstOrDefault(step => step.Id == request.StepId);
        if (selectedStep is not null && !string.Equals(node.Tier, selectedStep.Tier, StringComparison.OrdinalIgnoreCase))
        {
            return (null, Results.BadRequest(new { error = $"Choose a worker on the requested {selectedStep.Tier} tier so the task level stays unchanged." }));
        }

        return (node.Name, null);
    }

    // The plan as Markdown, and what happened while it ran, for reading in the morning.
    private static void MapExportRoutes(WebApplication app, FleetPlanStore planStore)
    {
        var group = app.MapGroup("/api/plans");
        group.MapGet("/{id}/markdown", (string id) =>
            planStore.Get(id) is { } plan
                ? Results.Text(PlanDocuments.ToMarkdown(plan), "text/markdown")
                : Results.NotFound());

        // What happened while the plan ran, for reading in the morning.
        group.MapGet("/{id}/report", (string id) =>
            planStore.Get(id) is { } plan
                ? Results.Text(PlanDocuments.ToReportMarkdown(plan), "text/markdown")
                : Results.NotFound());
    }
}
