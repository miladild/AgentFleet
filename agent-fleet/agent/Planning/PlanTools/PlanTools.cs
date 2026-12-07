using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// The tools the model uses to work with plans. The rules that matter are enforced in the collaborators it owns and in PlanGate
/// rather than asked for in a prompt: a step only counts as done when its own verify command passes (the command comes from the
/// approved plan, not from the model), steps go in order except within an approved parallel group, and nothing can be completed
/// before the user approves. This class builds those collaborators and delegates to them.
/// </summary>
internal sealed partial class PlanTools
{
    private readonly PlanGitRepository _git;
    private readonly PlanWorkSnapshots _snapshots;
    private readonly PlanLeftoverCleaner _leftovers;
    private readonly PlanDiagrams _diagrams;
    private readonly PlanProposer _proposer;
    private readonly PlanStepRunner _runner;
    private readonly PlanStepScopes _scopes;
    private readonly PlanStepCompletion _completion;

    /// <summary>Creates the plan tools over the plan store, the Mermaid checker and the command runner; the options turn on the optional checks.</summary>
    public PlanTools(
        FleetPlanStore store,
        IDiagramValidator validator,
        Func<string, string?, CancellationToken, Task<string>> runCommand,
        FleetContextJournal? journal = null,
        PlanToolsOptions? options = null)
    {
        options ??= new PlanToolsOptions();
        _git = new PlanGitRepository(runCommand);
        _snapshots = new PlanWorkSnapshots(_git, store, runCommand);
        _leftovers = new PlanLeftoverCleaner(_git, runCommand);
        _diagrams = new PlanDiagrams(validator);
        _proposer = new PlanProposer(store, _diagrams, journal, options);
        _runner = new PlanStepRunner(runCommand);
        _scopes = new PlanStepScopes(store);
        _completion = new PlanStepCompletion(store, _git, _runner);
    }

    /// <summary>
    /// Tracked files deleted while the plan runs that no step of it names, put back from git. Works in a git working tree
    /// only; elsewhere, and when git is missing, it does nothing. Returns the files put back.
    /// </summary>
    internal Task<IReadOnlyList<string>> RestoreUnnamedDeletionsAsync(PlanRecord plan, CancellationToken cancellationToken) =>
        _git.RestoreUnnamedDeletionsAsync(plan, cancellationToken);

    /// <summary>The files in a folder that git lists as untracked and does not ignore, relative to that folder; null when git cannot say.</summary>
    internal Task<IReadOnlyList<string>?> UntrackedFilesAsync(string? workingDirectory, CancellationToken cancellationToken) =>
        _git.UntrackedFilesAsync(workingDirectory, cancellationToken);

    /// <summary>Removes the files a test run created in the project folder, given the untracked files listed before the run.</summary>
    internal Task<LeftoverRemoval> RemoveTestRunLeftoversAsync(string workingDirectory, IReadOnlyList<string>? before, IReadOnlyList<string> plannedPaths, CancellationToken cancellationToken) =>
        _leftovers.RemoveTestRunLeftoversAsync(workingDirectory, before, plannedPaths, cancellationToken);

    /// <summary>The files git sees as changed in the plan's working directory, for the run report; null when git cannot say.</summary>
    public Task<string?> ChangedFilesAsync(string? workingDirectory, CancellationToken cancellationToken) =>
        _git.ChangedFilesAsync(workingDirectory, cancellationToken);

    /// <summary>The text of a file as one commit holds it, or null when git cannot say.</summary>
    internal Task<string?> ReadAtCommitAsync(PlanRecord plan, string commit, string relativePath, CancellationToken cancellationToken) =>
        _git.ReadAtCommitAsync(plan, commit, relativePath, cancellationToken);

    /// <summary>The files git sees as changed or new before an attempt, with their contents; null outside a git working tree.</summary>
    internal Task<WorkSnapshot?> SnapshotWorkAsync(PlanRecord plan, CancellationToken cancellationToken) =>
        _snapshots.SnapshotWorkAsync(plan, cancellationToken);

    /// <summary>Writes back the snapshot files an attempt discarded that no unfinished step names; returns the files put back.</summary>
    internal Task<IReadOnlyList<string>> RestoreDiscardedWorkAsync(PlanRecord plan, WorkSnapshot? snapshot, CancellationToken cancellationToken) =>
        _snapshots.RestoreDiscardedWorkAsync(plan, snapshot, cancellationToken);

    /// <summary>The files git sees as changed or new before the call against the same files after it, and the ones it deleted.</summary>
    internal Task<WorkChange> ChangedFilesSinceAsync(PlanRecord plan, WorkSnapshot? before, CancellationToken cancellationToken) =>
        _snapshots.ChangedFilesSinceAsync(plan, before, cancellationToken);

    /// <summary>Puts the project's changed and new files back to a snapshot taken earlier in the same run.</summary>
    internal Task<WorkRestore> RestoreToSnapshotAsync(PlanRecord plan, WorkSnapshot target, CancellationToken cancellationToken) =>
        _snapshots.RestoreToSnapshotAsync(plan, target, cancellationToken);

    /// <summary>
    /// Saves a proposed plan after its checks pass. The list-shaped arguments are taken as raw JSON on purpose (see PlanProposer).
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
        _proposer.ProposePlanAsync(title, goal, workingDirectory, assumptions, openQuestions, risks, diagram, steps, cancellationToken, plannerProposed, requirements);

    /// <summary>propose_plan for a plan file the user pointed to: the steps come from the file exactly as written.</summary>
    public Task<string> ProposePlanFromFileAsync(string planFile, CancellationToken cancellationToken) =>
        _proposer.ProposePlanFromFileAsync(planFile, cancellationToken);

    /// <summary>The same review propose_plan does, without saving anything: for a plan written outside the fleet.</summary>
    public IReadOnlyList<string> Review(string? workingDirectory, JsonElement? steps) =>
        _proposer.Review(workingDirectory, steps);

    /// <summary>Returns the plan with the given id, or the plan that is active when no id is given, as markdown with its marker; a plain message when there is none.</summary>
    public string GetPlan(string? planId) => _proposer.GetPlan(planId);

    /// <summary>Checks Mermaid source with the diagram checker and returns the verdict with the source, fenced for display.</summary>
    public Task<string> ValidateDiagramAsync(string code, CancellationToken cancellationToken) =>
        _diagrams.ValidateDiagramAsync(code, cancellationToken);

    /// <summary>Reads a list of text from whatever the model sent.</summary>
    internal static List<string> ToStringList(JsonElement? value) => PlanArguments.ToStringList(value);

    /// <summary>Reads the requirement list from whatever the model sent.</summary>
    internal static List<string> ToRequirementTexts(JsonElement? value) => PlanArguments.ToRequirementTexts(value);

    /// <summary>Reads the steps as objects, as plain strings, or as one numbered text block.</summary>
    internal static List<PlanStepInput> ToSteps(JsonElement? value) => PlanArguments.ToSteps(value);

    /// <summary>Runs a step's own check (see PlanStepRunner).</summary>
    internal Task<string> RunStepCheckAsync(PlanRecord plan, string command, CancellationToken cancellationToken, bool bounded = false) =>
        _runner.RunStepCheckAsync(plan, command, cancellationToken, bounded);

    /// <summary>Runs one of the environment doctor's commands the way a check runs.</summary>
    internal Task<(bool Succeeded, string Output)> RunRepairCommandAsync(PlanRecord plan, string command, CancellationToken cancellationToken) =>
        _runner.RunRepairCommandAsync(plan, command, cancellationToken);

    /// <summary>Runs a frozen test set's command the way a check runs and returns the whole output.</summary>
    internal Task<string> RunFrozenTestsAsync(PlanRecord plan, string command, CancellationToken cancellationToken) =>
        _runner.RunFrozenTestsAsync(plan, command, cancellationToken);

    /// <summary>The project folder of the plan step a conversation carries out, from the plan marker in the step's prompt.</summary>
    public string? StepWorkingDirectory(IEnumerable<Microsoft.Extensions.AI.ChatMessage> messages) =>
        _scopes.StepWorkingDirectory(messages);

    /// <summary>The project folder and the files named by the plan step a conversation carries out; null when it carries no plan marker.</summary>
    public (string? WorkingDirectory, IReadOnlyList<string> DeclaredPaths)? RunningStepScope(IEnumerable<Microsoft.Extensions.AI.ChatMessage> messages) =>
        _scopes.RunningStepScope(messages);

    /// <summary>A long check output as the next attempt sees it.</summary>
    internal static string ShortenCheckOutput(string result) => PlanCheckOutput.Shorten(result);

    /// <summary>The exit code a command's result starts with, or null when the result names none.</summary>
    internal static int? ExitCodeOf(string result) => PlanCheckOutput.ExitCodeOf(result);

    /// <summary>Runs the step's own verify command and only then marks it done (see PlanStepCompletion).</summary>
    public Task<StepCompletion> TryCompleteStepAsync(string planId, int stepId, string? note,
        CancellationToken cancellationToken, StepCompletionOptions? options = null) =>
        _completion.TryCompleteStepAsync(planId, stepId, note, cancellationToken, options);

    /// <summary>Records a step as done in the store, with the note the model gave, and returns the plan as it is after the change.</summary>
    public PlanRecord CommitStepDone(string planId, int stepId, string? note) =>
        _completion.CommitStepDone(planId, stepId, note);
}
