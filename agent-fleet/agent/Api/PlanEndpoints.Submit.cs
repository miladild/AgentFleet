namespace AgentFleet;

internal static partial class PlanEndpoints
{
    /// <summary>What a submitted plan is reviewed, stored and recorded with.</summary>
    private sealed record PlanSubmitServices(
        FleetPlanStore PlanStore,
        PlanTools PlanTools,
        FleetConfigStore ConfigStore,
        FleetContextStore ContextStore,
        FleetContextJournal ContextJournal);

    /// <summary>The chat a submitted plan is recorded under, with the wording it is handed out with.</summary>
    private sealed record PlanSubmission(string ContextId, string Title, string Goal, string Source)
    {
        public static PlanSubmission From(PlanSubmitRequest request, string title) => new(
            Guid.TryParse(request.ContextId, out Guid given) ? given.ToString("D") : Guid.NewGuid().ToString("D"),
            title,
            string.IsNullOrWhiteSpace(request.Goal) ? title : request.Goal.Trim(),
            string.IsNullOrWhiteSpace(request.Source) ? "api" : request.Source.Trim());
    }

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

        PlanSubmission submission = PlanSubmission.From(request, title);
        services.ContextStore.EnsureContext(submission.ContextId, title);
        string result = await ProposeInJournalAsync(services, request, submission, cancellationToken);
        if (PlanMarker.FindMarkerId(result) is not { } planId || services.PlanStore.Get(planId) is not { } plan)
        {
            return Results.BadRequest(new { error = result, problems = new[] { result } });
        }

        // The chat the plan came from is not the fleet's, so the record starts with the plan itself: the Sessions list
        // shows it, and "Continue a fleet chat" can pick it up later.
        string markdown = FleetPlanStore.ToMarkdown(plan);
        services.ContextStore.UpsertMessages(submission.ContextId, title, HandoffMessages(submission.ContextId, submission.Source, submission.Goal, markdown), submission.Source);

        if (request.Approve)
        {
            plan = services.PlanStore.Approve(planId, exportToProject: false) ?? plan;
        }

        return Results.Json(new { id = plan.Id, contextId = submission.ContextId, status = plan.Status, title = plan.Title, markdown, machines });
    }

    private static async Task<string> ProposeInJournalAsync(PlanSubmitServices services, PlanSubmitRequest request, PlanSubmission submission, CancellationToken cancellationToken)
    {
        using (services.ContextJournal.Push(new FleetRequestIdentity(submission.ContextId, RunId: null, Surface: submission.Source)))
        {
            return await services.PlanTools.ProposePlanAsync(
                submission.Title, submission.Goal, request.WorkingDirectory, request.Assumptions, request.OpenQuestions, request.Risks, diagram: null, request.Steps, cancellationToken, plannerProposed: false);
        }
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
