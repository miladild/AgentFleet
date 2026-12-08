namespace AgentFleet;

/// <summary>
/// The parts the model's plan tools and the plan runner work through, built together in one place so they share one git
/// repository helper and one command runner. The rules that matter are enforced in these parts and in PlanGate rather than
/// asked for in a prompt: a step only counts as done when its own verify command passes (the command comes from the approved
/// plan, not from the model), steps go in order except within an approved parallel group, and nothing can be completed before
/// the user approves. Callers use the part they need directly.
/// </summary>
internal sealed class PlanTools
{
    /// <summary>Creates the plan tools' parts over the plan store, the Mermaid checker and the command runner; the options turn on the optional checks.</summary>
    public PlanTools(
        FleetPlanStore store,
        IDiagramValidator validator,
        Func<string, string?, CancellationToken, Task<string>> runCommand,
        FleetContextJournal? journal = null,
        PlanToolsOptions? options = null)
    {
        options ??= new PlanToolsOptions();
        Git = new PlanGitRepository(runCommand);
        Snapshots = new PlanWorkSnapshots(Git, store, runCommand);
        Leftovers = new PlanLeftoverCleaner(Git, runCommand);
        Diagrams = new PlanDiagrams(validator);
        Proposer = new PlanProposer(store, Diagrams, journal, options);
        Commands = new PlanStepRunner(runCommand);
        Scopes = new PlanStepScopes(store);
        Completion = new PlanStepCompletion(store, Git, Commands);
    }

    /// <summary>What git says about the plan's working tree: changed and untracked files, and file text at a commit.</summary>
    public PlanGitRepository Git { get; }

    /// <summary>Snapshots of the project's changed files, taken before an attempt and put back after it.</summary>
    public PlanWorkSnapshots Snapshots { get; }

    /// <summary>Removes the files a test run left in the project folder.</summary>
    public PlanLeftoverCleaner Leftovers { get; }

    /// <summary>Checks Mermaid diagrams.</summary>
    public PlanDiagrams Diagrams { get; }

    /// <summary>Reviews, saves and reads plans.</summary>
    public PlanProposer Proposer { get; }

    /// <summary>Runs a step's check, the environment doctor's commands and frozen test sets.</summary>
    public PlanStepRunner Commands { get; }

    /// <summary>The project folder and files of the plan step a conversation carries out.</summary>
    public PlanStepScopes Scopes { get; }

    /// <summary>Runs the step's own verify command and only then marks it done.</summary>
    public PlanStepCompletion Completion { get; }
}
