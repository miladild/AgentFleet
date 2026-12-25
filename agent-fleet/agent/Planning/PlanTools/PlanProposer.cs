using System.Text.Json;

namespace AgentFleet;

/// <summary>Accepts a proposed plan: the review, saving, replacing older proposals, linking to the chat, reading a plan back and proposing from a plan file.</summary>
internal sealed class PlanProposer
{
    private readonly FleetPlanStore _store;
    private readonly PlanDiagrams _diagrams;
    private readonly FleetContextJournal? _journal;
    private readonly Func<string, bool>? _programExists;
    private readonly bool _workerWorkspacesEnabled;
    private readonly TestFirstMode _testFirst;

    /// <summary>Creates the proposer over the plan store and the diagram checks; the options turn on the optional checks.</summary>
    public PlanProposer(FleetPlanStore store, PlanDiagrams diagrams, FleetContextJournal? journal, PlanToolsOptions options)
    {
        _store = store;
        _diagrams = diagrams;
        _journal = journal;
        _testFirst = options.TestFirst;
        _programExists = options.ProgramExists;
        _workerWorkspacesEnabled = options.WorkerWorkspacesEnabled;
    }

    /// <summary>
    /// Saves a proposed plan after its checks pass. The list-shaped arguments are taken as raw JSON on purpose. Measured with
    /// the fleet's own model: it sent assumptions and risks as plain strings and steps as an array of strings, which a strictly
    /// typed schema rejects before this code runs - with the framework hiding the reason, so the model retried the same mistake.
    /// Accepting the shapes models really produce turns that into a plan instead of an error.
    /// </summary>
    public Task<string> ProposePlanAsync(
        string title,
        string goal,
        string? workingDirectory,
        JsonElement? assumptions,
        JsonElement? openQuestions,
        JsonElement? risks,
        string? diagram,
        JsonElement? steps,
        CancellationToken cancellationToken,
        bool plannerProposed = true,
        JsonElement? requirements = null) =>
        SaveProposalAsync(new PlanProposal(new PlanProposalText(title, goal, workingDirectory, diagram),
            new PlanProposalNotes(assumptions, openQuestions, risks), steps, requirements, plannerProposed), cancellationToken);

    private async Task<string> SaveProposalAsync(PlanProposal proposal, CancellationToken cancellationToken)
    {
        List<PlanStepInput> stepInputs = PlanArguments.ToSteps(proposal.Steps);
        if (stepInputs.Count == 0)
        {
            return "Error: the plan has no steps. Call propose_plan again with a steps array: each step an object with " +
                   "title, detail, files, verify and tier.";
        }

        var candidate = new PlanCandidate(proposal.Text.Goal, proposal.Text.WorkingDirectory, stepInputs,
            RequirementTexts(proposal.Requirements, proposal.PlannerProposed), proposal.PlannerProposed);

        List<string> problems = await PlanProblemsAsync(candidate, cancellationToken);
        if (problems.Count > 0)
        {
            return UnsavedProblemsReply(problems);
        }

        (string? diagramRefusal, string? diagramCode, string? diagramNote) = await _diagrams.CheckDiagramAsync(proposal.Text.Diagram, proposal.Text.Title, cancellationToken);
        if (diagramRefusal is not null)
        {
            return diagramRefusal;
        }

        return CreatePlanReply(proposal, candidate, diagramCode, diagramNote);
    }

    // The requirement list counts only under the test-first setting. The model that writes the plan has to send one for a long goal; a plan
    // written outside the fleet may, and one that sends none is not asked for it.
    private List<string>? RequirementTexts(JsonElement? requirements, bool plannerProposed)
    {
        List<string>? texts = _testFirst == TestFirstMode.On ? PlanArguments.ToRequirementTexts(requirements) : null;
        return plannerProposed || texts is { Count: > 0 } ? texts : null;
    }

    // What is wrong with the requirement list a plan written outside the fleet brings along.
    private static IEnumerable<string> SubmittedRequirementProblems(IReadOnlyList<string> texts, IReadOnlyList<PlanStepInput> steps) =>
        steps.Any(step => step.Kind == "tests")
            ? PlanRequirements.Problems(goal: string.Empty, texts)
            : ["The plan lists requirements, but no step has kind \"tests\", so nothing would check them: add a tests step or leave the list out."];

    private string CreatePlanReply(PlanProposal proposal, PlanCandidate candidate, string? diagramCode, string? diagramNote)
    {
        PlanRecord plan;
        try
        {
            plan = _store.Create(new PlanDraft(
                proposal.Text.Title,
                proposal.Text.Goal,
                proposal.Text.WorkingDirectory,
                PlanArguments.ToStringList(proposal.Notes.Assumptions),
                PlanArguments.ToStringList(proposal.Notes.OpenQuestions),
                PlanArguments.ToStringList(proposal.Notes.Risks),
                diagramCode,
                diagramNote,
                candidate.Steps,
                // Escalation to the hub follows the plan's scope, not the fleet mode (see RepairLadder): a plan runs
                // unattended, so a step its worker cannot fix is offered to the hub unless the user keeps the plan on
                // its workers at approval, where the choice is shown.
                PlanRecoveryScope.AllowHubRescue,
                Requirements: candidate.RequirementTexts is { Count: > 0 } ? candidate.RequirementTexts : null));
        }
        catch (ArgumentException exception)
        {
            return $"Error: {exception.Message}";
        }

        plan = LinkToContext(plan);
        string replaced = ReplaceOlderProposals(plan);

        return SavedReply(plan, replaced);
    }

    private static string UnsavedProblemsReply(List<string> problems) =>
        "The plan was NOT saved, because it would fail when it runs:\n" +
        string.Join('\n', problems.Select(problem => $"- {problem}")) +
        "\n\nFix these and call propose_plan again with the whole plan.";

    // Mistakes that would only show in the night, as a blocked plan: caught now, while the model that writes the plan can fix them.
    private async Task<List<string>> PlanProblemsAsync(PlanCandidate candidate, CancellationToken cancellationToken)
    {
        Func<string, bool>? programExists = _workerWorkspacesEnabled ? _ => true : _programExists;
        TestFirstMode testFirst = candidate.PlannerProposed ? _testFirst : TestFirstMode.Off;
        var problems = PlanReview.Problems(candidate.WorkingDirectory, candidate.Steps, programExists, testFirst).ToList();
        if (candidate.RequirementTexts is not null)
        {
            problems.AddRange(candidate.PlannerProposed
                ? PlanRequirements.Problems(candidate.Goal, candidate.RequirementTexts)
                : SubmittedRequirementProblems(candidate.RequirementTexts, candidate.Steps));
        }
        if (!_workerWorkspacesEnabled)
        {
            problems.AddRange(await ProjectToolchainReview.ProblemsAsync(candidate.WorkingDirectory, candidate.Steps, cancellationToken));
        }

        return problems;
    }

    private static string SavedReply(PlanRecord plan, string replaced) =>
        $"Plan saved. {PlanMarker.Marker(plan.Id)}{replaced}\n" +
        "The plan is waiting for the user's approval and nothing has been changed. Stop here. In two or three sentences " +
        "tell the user the plan is ready to review (in the Plans panel, or reply APPROVE), and mention any open question. " +
        "Do not start the work.\n\n" +
        PlanDocuments.ToMarkdown(plan);

    /// <summary>
    /// propose_plan for a plan file the user pointed to: the steps come from the file exactly as written (see
    /// PlanFile), then get the same review, store and approval as any other plan.
    /// </summary>
    public async Task<string> ProposePlanFromFileAsync(string planFile, CancellationToken cancellationToken)
    {
        PlanFileContent content;
        try
        {
            content = PlanFile.Read(planFile);
        }
        catch (Exception exception) when (exception is FormatException or IOException or UnauthorizedAccessException)
        {
            return $"The plan file could not be read: {exception.Message} Use propose_plan with the steps instead, " +
                   "or ask the user for the right file.";
        }

        string result = await ProposePlanAsync(
            content.Title,
            content.Goal,
            content.WorkingDirectory,
            JsonSerializer.SerializeToElement(content.Notes.Assumptions),
            openQuestions: null,
            JsonSerializer.SerializeToElement(content.Notes.Risks),
            diagram: null,
            JsonSerializer.SerializeToElement(content.Steps.Select(step => new
            {
                title = step.Title,
                detail = step.Detail,
                files = step.Files ?? [],
                verify = step.Verify,
                tier = step.Tier,
                parallelGroup = step.ParallelGroup,
                dependsOn = step.DependsOn
            })),
            cancellationToken, plannerProposed: false);

        return result.StartsWith("Plan saved", StringComparison.Ordinal)
            ? result
            : result.Replace("call propose_plan again with the whole plan", "tell the user what to change in the plan file");
    }

    /// <summary>The same review propose_plan does, without saving anything: for a plan written outside the fleet.</summary>
    public IReadOnlyList<string> Review(string? workingDirectory, JsonElement? steps, JsonElement? requirements = null)
    {
        List<PlanStepInput> stepInputs = PlanArguments.ToSteps(steps);
        if (stepInputs.Count == 0)
        {
            return ["The plan has no steps: send steps as an array of objects with title, detail, files, verify and tier."];
        }

        IReadOnlyList<string> problems = PlanReview.Problems(workingDirectory, stepInputs, _workerWorkspacesEnabled ? _ => true : _programExists);
        return RequirementTexts(requirements, plannerProposed: false) is { } texts
            ? [.. problems, .. SubmittedRequirementProblems(texts, stepInputs)]
            : problems;
    }

    // One chat, one plan waiting for approval: a revised plan replaces the earlier proposal instead of leaving two
    // sets of Approve buttons (measured: the model that writes the plan called propose_plan three times in one turn).
    private string ReplaceOlderProposals(PlanRecord plan)
    {
        if (plan.ContextId is null)
        {
            return string.Empty;
        }

        var replaced = new List<string>();
        foreach (PlanSummary summary in _store.List().Where(summary => summary.Status == PlanStatus.AwaitingApproval && summary.Id != plan.Id))
        {
            if (_store.Get(summary.Id) is { } older && older.ContextId == plan.ContextId && _store.Reject(older.Id) is not null)
            {
                replaced.Add(older.Id);
            }
        }

        return replaced.Count == 0
            ? string.Empty
            : $"\nIt replaces the earlier proposal in this conversation ({string.Join(", ", replaced.Select(PlanMarker.Marker))}), which is withdrawn.";
    }

    // A plan proposed in a chat belongs to that chat's durable context, so what the user decided while
    // planning is still there when the plan runs, whichever machine runs each step.
    private PlanRecord LinkToContext(PlanRecord plan)
    {
        FleetRequestIdentity? identity = _journal?.Current;
        if (_journal is null || identity is null)
        {
            return plan;
        }

        try
        {
            PlanRecord linked = _store.Update(plan.Id, current => current with { ContextId = identity.ContextId }) ?? plan;
            _journal.Store.UpsertTask(identity.ContextId, FleetPlanContext.PlanTaskId(plan.Id), new FleetTaskDetails("plan", PlanStatus.AwaitingApproval, plan.Title));
            _journal.Store.AppendEvent(
                identity.ContextId,
                FleetContextEventKind.PlanTransition,
                new { planId = plan.Id, to = PlanStatus.AwaitingApproval, note = $"Plan proposed: {plan.Title} ({plan.Steps.Count} steps)" },
                new FleetEventAttribution(FleetPlanContext.PlanTaskId(plan.Id), Actor: "assistant", Agent: "fleet"));
            return linked;
        }
        catch (Exception)
        {
            return plan;
        }
    }

    /// <summary>Returns the plan with the given id, or the plan that is active when no id is given, as markdown with its marker; a plain message when there is none.</summary>
    public string GetPlan(string? planId)
    {
        PlanRecord? plan = string.IsNullOrWhiteSpace(planId) ? _store.FindActive() : _store.Get(planId.Trim());
        return plan is null
            ? "There is no plan to show."
            : $"{PlanMarker.Marker(plan.Id)}\n{PlanDocuments.ToMarkdown(plan)}";
    }
}
