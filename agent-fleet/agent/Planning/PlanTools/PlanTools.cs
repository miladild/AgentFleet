using System.Collections.Concurrent;
using System.Text.Json;

namespace AgentFleet;

/// <summary>The reply to a step completion attempt: whether the step is done, the message for the model, and the check's details.</summary>
/// <param name="Done">True when the step's check passed or the step was already done; false when the reply refuses or fails the step.</param>
/// <param name="Message">The reply text the model reads.</param>
/// <param name="Output">The check's output, shown to the model when the check failed.</param>
/// <param name="Restored">Files the fleet put back from git because the step deleted them and no step names them.</param>
/// <param name="ExitCode">The exit code the step's check reported, when it ran and reported one; null otherwise.</param>
internal sealed record StepCompletion(bool Done, string Message, string? Output = null, string? Restored = null, int? ExitCode = null);

/// <summary>
/// The tools the model uses to work with plans. The rules that matter are enforced here
/// and in PlanGate rather than asked for in a prompt: a step only counts as done when its
/// own verify command passes (the command comes from the approved plan, not from the
/// model), steps go in order except within an approved parallel group, and nothing can be completed before the user approves.
/// </summary>
internal sealed partial class PlanTools
{
    private const int MaxVerifyOutputCharacters = 2500;
    private const int MaxDiagramAttempts = 2;
    private const int MaxDiagramCharacters = 6000;

    private readonly FleetPlanStore _store;
    private readonly IDiagramValidator _validator;
    private readonly Func<string, string?, CancellationToken, Task<string>> _runCommand;
    private readonly FleetContextJournal? _journal;
    private readonly Func<string, bool>? _programExists;
    private readonly bool _workerWorkspacesEnabled;
    private readonly TestFirstMode _testFirst;
    private readonly ConcurrentDictionary<string, int> _diagramAttempts = new(StringComparer.Ordinal);

    /// <summary>Creates the plan tools over the plan store, the Mermaid checker and the command runner; the options turn on the optional checks.</summary>
    public PlanTools(
        FleetPlanStore store,
        IDiagramValidator validator,
        Func<string, string?, CancellationToken, Task<string>> runCommand,
        FleetContextJournal? journal = null,
        PlanToolsOptions? options = null)
    {
        options ??= new PlanToolsOptions();
        _testFirst = options.TestFirst;
        _programExists = options.ProgramExists;
        _workerWorkspacesEnabled = options.WorkerWorkspacesEnabled;
        _store = store;
        _validator = validator;
        _runCommand = runCommand;
        _journal = journal;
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
        List<PlanStepInput> stepInputs = ToSteps(proposal.Steps);
        if (stepInputs.Count == 0)
        {
            return "Error: the plan has no steps. Call propose_plan again with a steps array: each step an object with " +
                   "title, detail, files, verify and tier.";
        }

        // Only a plan that the model that writes the plan proposed, under the test-first setting, has a requirement list; the other routes and the setting off ignore it.
        List<string>? requirementTexts = proposal.PlannerProposed && _testFirst == TestFirstMode.On ? ToRequirementTexts(proposal.Requirements) : null;
        var candidate = new PlanCandidate(proposal.Text.Goal, proposal.Text.WorkingDirectory, stepInputs, requirementTexts, proposal.PlannerProposed);

        List<string> problems = await PlanProblemsAsync(candidate, cancellationToken);
        if (problems.Count > 0)
        {
            return UnsavedProblemsReply(problems);
        }

        (string? diagramRefusal, string? diagramCode, string? diagramNote) = await CheckDiagramAsync(proposal.Text.Diagram, proposal.Text.Title, cancellationToken);
        if (diagramRefusal is not null)
        {
            return diagramRefusal;
        }

        return CreatePlanReply(proposal, candidate, diagramCode, diagramNote);
    }

    private string CreatePlanReply(PlanProposal proposal, PlanCandidate candidate, string? diagramCode, string? diagramNote)
    {
        PlanRecord plan;
        try
        {
            plan = _store.Create(new PlanDraft(
                proposal.Text.Title,
                proposal.Text.Goal,
                proposal.Text.WorkingDirectory,
                ToStringList(proposal.Notes.Assumptions),
                ToStringList(proposal.Notes.OpenQuestions),
                ToStringList(proposal.Notes.Risks),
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
            problems.AddRange(PlanRequirements.Problems(candidate.Goal, candidate.RequirementTexts));
        }
        if (!_workerWorkspacesEnabled)
        {
            problems.AddRange(await ProjectToolchainReview.ProblemsAsync(candidate.WorkingDirectory, candidate.Steps, cancellationToken));
        }

        return problems;
    }

    // Checks the optional diagram. The first element is a reply to send back instead of saving the plan. Otherwise the
    // elements are the diagram code and a note to keep with the plan. A second syntax failure for the same title keeps
    // the plan and drops the diagram.
    private async Task<(string? Refusal, string? Code, string? Note)> CheckDiagramAsync(string? diagram, string title, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(diagram))
        {
            return (null, null, null);
        }

        if (diagram.Length > MaxDiagramCharacters)
        {
            return ($"Error: the diagram is longer than {MaxDiagramCharacters} characters. Make it smaller and call propose_plan again.", null, null);
        }

        DiagramCheck check = await _validator.CheckAsync(diagram, cancellationToken);
        string attemptKey = title.Trim().ToLowerInvariant();
        if (check.Valid)
        {
            return (null, check.Code, check.Validated ? null : "The diagram could not be checked for syntax errors.");
        }

        int attempts = _diagramAttempts.AddOrUpdate(attemptKey, 1, (_, count) => count + 1);
        if (attempts < MaxDiagramAttempts)
        {
            return ("The plan was NOT saved because its Mermaid diagram has a syntax error:\n" +
                    $"{check.Error}\n\n" +
                    "Fix the diagram and call propose_plan again with the same steps. Put every node label in double " +
                    "quotes, for example A[\"Label (details)\"], and avoid special characters in ids.", null, null);
        }

        // A second failure: keep the plan, drop the diagram, and say so. A plan is worth
        // more than its picture.
        return (null, null, $"The diagram was left out because it kept failing to parse ({check.Error}).");
    }

    private static string SavedReply(PlanRecord plan, string replaced) =>
        $"Plan saved. {PlanMarker.Marker(plan.Id)}{replaced}\n" +
        "The plan is waiting for the user's approval and nothing has been changed. Stop here. In two or three sentences " +
        "tell the user the plan is ready to review (in the Plans panel, or reply APPROVE), and mention any open question. " +
        "Do not start the work.\n\n" +
        PlanDocuments.ToMarkdown(plan);

    private const long MaxSnapshotFileBytes = 2_000_000;
    private const long MaxSnapshotBytes = 50_000_000;

    private static readonly string[] RequirementFields = ["text", "description", "requirement", "statement", "title", "name"];

    private const int MaxCheckSummaryCharacters = 1500;
}
