namespace AgentFleet;

/// <summary>The routes that decide a plan: approve it, skip a step, retry a step, reject it and stop it.</summary>
internal static partial class PlanEndpoints
{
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
        var group = app.MapGroup("/api/plans");
        group.MapPost("/{id}/approve", async (string id, HttpRequest http, CancellationToken cancellationToken) =>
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
            catch (PlanStartRefusedException exception)
            {
                return Results.Conflict(new { error = exception.Message });
            }
        });
    }

    // Approves a blocked plan again so it goes on, or answers 409 when no plan may start now (a long job uses the machines).
    private static (PlanRecord? Plan, IResult? Refused) Resume(FleetPlanStore planStore, string id)
    {
        try
        {
            return (planStore.Approve(id, retryStopped: false), null);
        }
        catch (PlanStartRefusedException exception)
        {
            return (null, Results.Conflict(new { error = exception.Message }));
        }
    }

    // The 409 for a request that would start a plan while a long job uses the machines, checked before anything is changed.
    private static IResult? StartConflict(FleetPlanStore planStore) =>
        planStore.StartRefusal() is { } refusal ? Results.Conflict(new { error = refusal }) : null;

    // Skips one step of a plan, and optionally resumes a blocked plan with it.
    private static void MapSkipRoute(WebApplication app, FleetPlanStore planStore, PlanRunner planRunner)
    {
        var group = app.MapGroup("/api/plans");
        // A plan the user carries past one step: the step counts as done without its check. A blocked plan, with resume, is
        // approved again at once and goes on with what was waiting; a plan that is still running just goes on, because only the
        // steps that depended on the skipped one were waiting. The other parked steps stay parked.
        group.MapPost("/{id}/skip", (string id, int step, bool resume = false) =>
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

            if (resume && plan.Status == PlanStatus.Blocked && StartConflict(planStore) is { } conflict)
            {
                return conflict;
            }

            PlanRecord? skipped = planRunner.SkipStep(id, step);
            if (resume && skipped?.Status == PlanStatus.Blocked)
            {
                (PlanRecord? resumed, IResult? refused) = Resume(planStore, id);
                if (refused is not null) return refused;
                skipped = resumed ?? skipped;
            }

            return skipped is null ? Results.NotFound() : Results.Json(skipped);
        });
    }

    // Tries one step again, and approves a blocked plan so it goes on with that step.
    private static void MapRetryRoute(WebApplication app, FleetPlanStore planStore)
    {
        var group = app.MapGroup("/api/plans");
        // One parked or stopped step tried again with a fresh repair ladder, the rest of the plan left alone. A plan that is still
        // running picks the step up by itself; a blocked plan is approved again to go on with it (the other parked steps stay parked).
        group.MapPost("/{id}/retry", (string id, int step) =>
        {
            PlanRecord? plan = planStore.Get(id);
            if (plan is null || plan.Steps.All(candidate => candidate.Id != step))
            {
                return Results.NotFound();
            }

            if (plan.Status == PlanStatus.Blocked && StartConflict(planStore) is { } conflict)
            {
                return conflict;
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
                (PlanRecord? resumed, IResult? refused) = Resume(planStore, id);
                if (refused is not null) return refused;
                retried = resumed ?? retried;
            }

            return Results.Json(retried);
        });
    }

    // Rejects a plan that is not done yet.
    private static void MapRejectRoute(WebApplication app, FleetPlanStore planStore, PlanRunner planRunner)
    {
        var group = app.MapGroup("/api/plans");
        group.MapPost("/{id}/reject", (string id) => RejectPlan(planStore, planRunner, id));
    }

    /// <summary>
    /// The reject call itself, apart from the route so a test can make it without a server. A plan that runs, or that the
    /// runner holds, must be stopped first. A done or rejected plan is final, so the store keeps it as it is.
    /// </summary>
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

    // Stopping a running plan.
    private static void MapStopRoute(WebApplication app, FleetPlanStore planStore, PlanRunner planRunner)
    {
        var group = app.MapGroup("/api/plans");
        group.MapPost("/{id}/stop", (string id) =>
            planStore.Get(id) is null
                ? Results.NotFound()
                : planRunner.Stop(id)
                    ? Results.Json(planStore.Get(id))
                    : Results.BadRequest(new { error = "This plan is not running." }));
    }
}
