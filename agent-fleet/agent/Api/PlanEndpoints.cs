namespace AgentFleet;

/// <summary>Plans: reading them, approving, steering a run and taking a plan written outside the fleet.</summary>
internal static class PlanEndpoints
{
    public static void Map(WebApplication app, FleetPlanStore planStore, PlanRunner planRunner, PlanTools planTools, FleetOptions fleetOptions, FleetConfigStore fleetConfigStore, FleetContextStore contextStore, FleetContextJournal contextJournal)
    {
        MapReadRoutes(app, planStore);
        MapMachineRoutes(app, planStore, fleetOptions);
        MapExportRoutes(app, planStore);
        MapApprovalRoutes(app, planStore, planRunner);
        MapSubmitAndStopRoutes(app, planStore, planRunner, planTools, fleetConfigStore, contextStore, contextJournal);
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

            string? machine = null;
            if (!string.IsNullOrWhiteSpace(request.Machine))
            {
                FleetNodeDefinition? node = fleetOptions.Nodes.FirstOrDefault(candidate =>
                    !candidate.Vision && !candidate.Fallback && candidate.Workspace is not null &&
                    string.Equals(candidate.Name, request.Machine.Trim(), StringComparison.OrdinalIgnoreCase));
                if (node is null)
                {
                    return Results.BadRequest(new { error = "Choose a configured worker with its own workspace; hub and vision machines cannot own plan workspaces." });
                }

                PlanStep? selectedStep = planStore.Get(id)?.Steps.FirstOrDefault(step => step.Id == request.StepId);
                if (selectedStep is not null && !string.Equals(node.Tier, selectedStep.Tier, StringComparison.OrdinalIgnoreCase))
                {
                    return Results.BadRequest(new { error = $"Choose a worker on the requested {selectedStep.Tier} tier so the task level stays unchanged." });
                }

                machine = node.Name;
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

    // Approving a plan, and the decisions taken on one step or on the whole plan: skip, try again, reject.
    private static void MapApprovalRoutes(WebApplication app, FleetPlanStore planStore, PlanRunner planRunner)
    {
        MapApproveRoute(app, planStore);
        MapSkipRoute(app, planStore, planRunner);
        MapRetryRoute(app, planStore);
        MapRejectRoute(app, planStore, planRunner);
    }

    // Starts an awaiting or blocked plan, after reading the approval options from the request body.
    private static void MapApproveRoute(WebApplication app, FleetPlanStore planStore)
    {
        app.MapPost("/api/plans/{id}/approve", async (string id, HttpRequest http, CancellationToken cancellationToken) =>
        {
            (PlanApprovalRequest? body, string? bodyError) = await PlanApprovalBody.ReadAsync(http, cancellationToken);
            if (body is null)
            {
                return Results.BadRequest(new { error = bodyError });
            }

            PlanRecord? plan = planStore.Get(id);
            if (plan is null)
            {
                return Results.NotFound();
            }

            if (plan.Status is not (PlanStatus.AwaitingApproval or PlanStatus.Blocked))
            {
                return Results.BadRequest(new { error = $"This plan is {plan.Status.Replace('-', ' ')}, so it cannot be approved." });
            }

            try
            {
                PlanRecord? approved = planStore.Approve(id, body.ExportToProject, body.RecoveryScope, body.HealChecks, autoRetries: body.AutoRetries, review: body.Review);
                return approved is null
                    ? Results.NotFound()
                    : Results.Json(approved);
            }
            catch (PlanExportException exception)
            {
                return Results.BadRequest(new { error = exception.Message });
            }
        });
    }

    // Skips one step of a plan, and optionally resumes a blocked plan with it.
    private static void MapSkipRoute(WebApplication app, FleetPlanStore planStore, PlanRunner planRunner)
    {
        // A plan the user carries past one step: the step counts as done without its check. A blocked plan, with resume, is
        // approved again at once and goes on with what was waiting; a plan that is still running just goes on, because only the
        // steps that depended on the skipped one were waiting. The other parked steps stay parked.
        app.MapPost("/api/plans/{id}/skip", (string id, int step, bool resume = false) =>
        {
            PlanRecord? plan = planStore.Get(id);
            if (plan is null || plan.Steps.All(candidate => candidate.Id != step))
            {
                return Results.NotFound();
            }

            bool parkedInRunningPlan = plan.Status == PlanStatus.Running && plan.Steps.First(candidate => candidate.Id == step).Status == StepStatus.Parked;
            if (plan.Status != PlanStatus.Blocked && !parkedInRunningPlan)
            {
                return Results.BadRequest(new { error = $"This plan is {plan.Status.Replace('-', ' ')}; only a stopped or blocked plan, or a parked step of a running one, can be skipped." });
            }

            PlanRecord? skipped = planRunner.SkipStep(id, step);
            if (resume && skipped?.Status == PlanStatus.Blocked)
            {
                skipped = planStore.Approve(id, retryStopped: false) ?? skipped;
            }

            return skipped is null ? Results.NotFound() : Results.Json(skipped);
        });
    }

    // Tries one step again, and approves a blocked plan so it goes on with that step.
    private static void MapRetryRoute(WebApplication app, FleetPlanStore planStore)
    {
        // One parked or stopped step tried again with a fresh repair ladder, the rest of the plan left alone. A plan that is still
        // running picks the step up by itself; a blocked plan is approved again to go on with it (the other parked steps stay parked).
        app.MapPost("/api/plans/{id}/retry", (string id, int step) =>
        {
            PlanRecord? plan = planStore.Get(id);
            if (plan is null || plan.Steps.All(candidate => candidate.Id != step))
            {
                return Results.NotFound();
            }

            PlanRecord? retried = planStore.RetryStep(id, step);
            if (retried is null)
            {
                return Results.NotFound();
            }

            if (retried.Steps.First(candidate => candidate.Id == step).Status != StepStatus.Pending)
            {
                return Results.BadRequest(new { error = "Only a parked or stopped step of a running or blocked plan can be tried again." });
            }

            if (retried.Status == PlanStatus.Blocked)
            {
                retried = planStore.Approve(id, retryStopped: false) ?? retried;
            }

            return Results.Json(retried);
        });
    }

    // Rejects a plan that is not done yet.
    private static void MapRejectRoute(WebApplication app, FleetPlanStore planStore, PlanRunner planRunner)
    {
        app.MapPost("/api/plans/{id}/reject", (string id) => RejectPlan(planStore, planRunner, id));
    }

    // The reject call itself, apart from the route so a test can make it without a server. A plan that runs, or that the runner
    // holds, must be stopped first. A done or rejected plan is final, so the store keeps it as it is; the messages here say why.
    internal static IResult RejectPlan(FleetPlanStore planStore, PlanRunner planRunner, string id)
    {
        PlanRecord? plan = planStore.Get(id);
        if (plan is null)
        {
            return Results.NotFound();
        }

        if (planRunner.IsRunning(id) || plan.Status is PlanStatus.Approved or PlanStatus.Running)
        {
            return RejectConflict("Stop the plan first, then reject it.");
        }

        if (plan.Status == PlanStatus.Done)
        {
            return RejectConflict("This plan is already done.");
        }

        if (plan.Status == PlanStatus.Rejected)
        {
            return RejectConflict("This plan is already rejected.");
        }

        return Results.Json(planStore.Reject(id));
    }

    private static IResult RejectConflict(string error) => Results.Conflict(new { error });

    // Taking in a plan written outside the fleet, and stopping a running one.
    private static void MapSubmitAndStopRoutes(WebApplication app, FleetPlanStore planStore, PlanRunner planRunner, PlanTools planTools,
        FleetConfigStore fleetConfigStore, FleetContextStore contextStore, FleetContextJournal contextJournal)
    {
        MapSubmitRoute(app, new PlanSubmitServices(planStore, planTools, fleetConfigStore, contextStore, contextJournal));

        app.MapPost("/api/plans/{id}/stop", (string id) =>
            planStore.Get(id) is null
                ? Results.NotFound()
                : planRunner.Stop(id)
                    ? Results.Json(planStore.Get(id))
                    : Results.BadRequest(new { error = "This plan is not running." }));
    }

    /// <summary>What a submitted plan is reviewed, stored and recorded with.</summary>
    private sealed record PlanSubmitServices(
        FleetPlanStore PlanStore,
        PlanTools PlanTools,
        FleetConfigStore ConfigStore,
        FleetContextStore ContextStore,
        FleetContextJournal ContextJournal);

    // A plan written outside the fleet, for example by GitHub Copilot in VS Code (the extension's "Run a plan on Agent
    // Fleet" tool). It gets the same review and store as propose_plan, and a durable record of its own, so every machine
    // that runs a step is handed the plan's history. dryRun only reviews it; approve starts it at once, for a caller that
    // already had the user confirm it.
    private static void MapSubmitRoute(WebApplication app, PlanSubmitServices services) =>
        app.MapPost("/api/plans", (PlanSubmitRequest request, CancellationToken cancellationToken) =>
            SubmitPlanAsync(request, services, cancellationToken));

    private static async Task<IResult> SubmitPlanAsync(PlanSubmitRequest request, PlanSubmitServices services, CancellationToken cancellationToken)
    {
        string title = request.Title?.Trim() ?? string.Empty;
        IReadOnlyList<string> problems = title.Length == 0
            ? ["The plan needs a title."]
            : services.PlanTools.Review(request.WorkingDirectory, request.Steps);
        string machines = MachinesByTier(services.ConfigStore);
        if (problems.Count > 0)
        {
            return Results.BadRequest(new { error = "The plan would fail when it runs, so it was not saved.", problems, machines });
        }

        if (request.DryRun)
        {
            return Results.Json(new { problems, machines });
        }

        string contextId = Guid.TryParse(request.ContextId, out Guid given) ? given.ToString("D") : Guid.NewGuid().ToString("D");
        string source = string.IsNullOrWhiteSpace(request.Source) ? "api" : request.Source.Trim();
        string goal = string.IsNullOrWhiteSpace(request.Goal) ? title : request.Goal.Trim();
        services.ContextStore.EnsureContext(contextId, title);
        string result;
        using (services.ContextJournal.Push(new FleetRequestIdentity(contextId, RunId: null, Surface: source)))
        {
            result = await services.PlanTools.ProposePlanAsync(
                title, goal, request.WorkingDirectory, request.Assumptions, request.OpenQuestions, request.Risks, diagram: null, request.Steps, cancellationToken, plannerProposed: false);
        }

        if (FleetPlanStore.FindMarkerId(result) is not { } planId || services.PlanStore.Get(planId) is not { } plan)
        {
            return Results.BadRequest(new { error = result, problems = new[] { result } });
        }

        // The chat the plan came from is not the fleet's, so the record starts with the plan itself: the Sessions list
        // shows it, and "Continue a fleet chat" can pick it up later.
        string markdown = FleetPlanStore.ToMarkdown(plan);
        services.ContextStore.UpsertMessages(contextId, title, HandoffMessages(contextId, source, goal, markdown), source);

        if (request.Approve)
        {
            plan = services.PlanStore.Approve(planId, exportToProject: false) ?? plan;
        }

        return Results.Json(new { id = plan.Id, contextId, status = plan.Status, title = plan.Title, markdown, machines });
    }

    // Which machines take which tier, so whoever confirms the plan sees where its steps will run.
    private static string MachinesByTier(FleetConfigStore fleetConfigStore) =>
        string.Join("; ", FleetTiers.All
            .Select(tier => (Tier: tier, Nodes: fleetConfigStore.Current.Nodes
                .Where(node => !node.Vision && string.Equals(node.Tier ?? FleetTiers.Standard, tier, StringComparison.OrdinalIgnoreCase))
                .Select(node => $"{node.Name} ({node.Model})")
                .ToList()))
            .Where(entry => entry.Nodes.Count > 0)
            .Select(entry => $"{entry.Tier}: {string.Join(", ", entry.Nodes)}"));

    private static System.Text.Json.JsonElement HandoffMessages(string contextId, string source, string goal, string markdown) =>
        System.Text.Json.JsonSerializer.SerializeToElement(new[]
        {
            new { id = $"{contextId[..8]}-handoff", role = "user", content = $"Carry out this plan, written with {source}: {goal}" },
            new { id = $"{contextId[..8]}-plan", role = "assistant", content = markdown }
        });
}
