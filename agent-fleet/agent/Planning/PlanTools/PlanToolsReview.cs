using System.Text.Json;

namespace AgentFleet;

/// <summary>Accepts a proposed plan: from a file, the review, replacing older proposals, linking to the chat, reading a plan back and checking its diagram.</summary>
internal sealed partial class PlanTools
{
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
    public IReadOnlyList<string> Review(string? workingDirectory, JsonElement? steps)
    {
        List<PlanStepInput> stepInputs = ToSteps(steps);
        return stepInputs.Count == 0
            ? ["The plan has no steps: send steps as an array of objects with title, detail, files, verify and tier."]
            : PlanReview.Problems(workingDirectory, stepInputs, _workerWorkspacesEnabled ? _ => true : _programExists);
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

    /// <summary>Checks Mermaid source with the diagram checker and returns the verdict with the source, fenced for display.</summary>
    public async Task<string> ValidateDiagramAsync(string code, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return "Error: provide Mermaid source to validate.";
        }

        if (code.Length > MaxDiagramCharacters)
        {
            return $"Error: the diagram is longer than {MaxDiagramCharacters} characters.";
        }

        DiagramCheck check = await _validator.CheckAsync(code, cancellationToken);
        string fencedCode = $"```mermaid\n{check.Code}\n```";
        if (!check.Validated)
        {
            return "The Mermaid checker is unavailable, so this source is unchecked. The checker applied its safe formatting fixes; " +
                   "you can still use or edit the source below.\n\n" + fencedCode;
        }

        return check.Valid
            ? "The Mermaid source is valid after safe formatting fixes.\n\n" + fencedCode
            : $"The Mermaid source is invalid: {check.Error}\n\nSanitized source:\n\n{fencedCode}";
    }
}
