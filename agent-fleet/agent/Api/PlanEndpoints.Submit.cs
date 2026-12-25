namespace AgentFleet;

/// <summary>The routes that take a plan written outside the fleet, and the chat it is recorded under.</summary>
internal static partial class PlanEndpoints
{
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
        app.MapGroup("/api/plans").MapPost("", (PlanSubmitRequest request, CancellationToken cancellationToken) =>
            SubmitPlanAsync(request, services, cancellationToken));

    private static async Task<IResult> SubmitPlanAsync(PlanSubmitRequest request, PlanSubmitServices services, CancellationToken cancellationToken)
    {
        string title = request.Title?.Trim() ?? string.Empty;
        IReadOnlyList<string> problems = title.Length == 0
            ? ["The plan needs a title."]
            : services.Proposer.Review(request.WorkingDirectory, request.Steps, request.Requirements);
        string machines = MachinesByTier(services.ConfigStore);
        if (problems.Count > 0)
        {
            return Results.BadRequest(new { error = "The plan would fail when it runs, so it was not saved.", problems, machines });
        }

        if (request.DryRun)
        {
            return Results.Json(new { problems, machines });
        }

        // A plan that is to start at once is not saved while it could not start (a long job uses the machines).
        if (request.Approve && services.PlanStore.StartRefusal() is { } refusal)
        {
            return Results.Conflict(new { error = refusal });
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
        string markdown = PlanDocuments.ToMarkdown(plan);
        services.ContextStore.UpsertMessages(submission.ContextId, title, HandoffMessages(submission.ContextId, submission.Source, submission.Goal, markdown), submission.Source);

        if (request.Approve)
        {
            try
            {
                plan = services.PlanStore.Approve(planId, exportToProject: false) ?? plan;
            }
            catch (PlanStartRefusedException exception)
            {
                // Saved, but not started: it waits for approval like any other plan.
                return Results.Conflict(new { error = exception.Message, id = plan.Id, contextId = submission.ContextId });
            }
        }

        return Results.Json(new { id = plan.Id, contextId = submission.ContextId, status = plan.Status, title = plan.Title, markdown, machines });
    }

    private static async Task<string> ProposeInJournalAsync(PlanSubmitServices services, PlanSubmitRequest request, PlanSubmission submission, CancellationToken cancellationToken)
    {
        using (services.ContextJournal.Push(new FleetRequestIdentity(submission.ContextId, RunId: null, Surface: submission.Source)))
        {
            return await services.Proposer.ProposePlanAsync(
                submission.Title, submission.Goal, request.WorkingDirectory, request.Assumptions, request.OpenQuestions, request.Risks, diagram: null, request.Steps, cancellationToken, plannerProposed: false, request.Requirements);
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
