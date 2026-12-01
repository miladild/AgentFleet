namespace AgentFleet;

/// <summary>Plans: reading them, approving, steering a run and taking a plan written outside the fleet.</summary>
internal static partial class PlanEndpoints
{
    public static void Map(WebApplication app, FleetPlanStore planStore, PlanRunner planRunner, PlanTools planTools, FleetOptions fleetOptions, FleetConfigStore fleetConfigStore, FleetContextStore contextStore, FleetContextJournal contextJournal)
    {
        MapReadRoutes(app, planStore);
        MapMachineRoutes(app, planStore, fleetOptions);
        MapExportRoutes(app, planStore);
        MapApprovalRoutes(app, planStore, planRunner);
        MapSubmitRoute(app, new PlanSubmitServices(planStore, planTools, fleetConfigStore, contextStore, contextJournal));
        MapStopRoute(app, planStore, planRunner);
    }

    // Reading the saved plans, one at a time or as a list.
    private static void MapReadRoutes(WebApplication app, FleetPlanStore planStore)
    {
        app.MapGet("/api/plans", () => Results.Json(planStore.List()));

        app.MapGet("/api/plans/{id}", (string id) =>
            planStore.Get(id) is { } plan ? Results.Json(plan) : Results.NotFound());
    }

    // Choosing which configured worker runs a step.
    private static void MapMachineRoutes(WebApplication app, FleetPlanStore planStore, FleetOptions fleetOptions)
    {
        app.MapPost("/api/plans/{id}/machine", (string id, StepMachineRequest request) =>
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
        app.MapGet("/api/plans/{id}/markdown", (string id) =>
            planStore.Get(id) is { } plan
                ? Results.Text(FleetPlanStore.ToMarkdown(plan), "text/markdown")
                : Results.NotFound());

        // What happened while the plan ran, for reading in the morning.
        app.MapGet("/api/plans/{id}/report", (string id) =>
            planStore.Get(id) is { } plan
                ? Results.Text(FleetPlanStore.ToReportMarkdown(plan), "text/markdown")
                : Results.NotFound());
    }
}
