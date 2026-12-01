using System.Text;

namespace AgentFleet;

internal sealed record PlanStepPromptParts(string Role, string Step, string Check)
{
    public string Text => Role + Step + Check;

    internal static PlanStepPromptParts Create(PlanRecord plan, PlanStep step, bool parallelGroup,
        bool workerWorkspace, string? workerMachine)
    {
        var text = new StringBuilder();
        text.AppendLine(workerWorkspace
            ? $"You are carrying out ONE step of an approved plan in the isolated workspace of the selected worker ({workerMachine ?? "worker"}). Do only this step. Use project-relative paths with Fleet tools; the hub's absolute project path is not available."
            : $"You are carrying out ONE step of an approved plan, on the user's own machine ({HubPlatform.Name}: use that system's own path style). Do only this step.");
        text.AppendLine();
        string role = text.ToString();
        text.Clear();
        text.AppendLine();
        text.AppendLine($"This step ({step.Id} of {plan.Steps.Count}): {step.Title}");
        if (!string.IsNullOrWhiteSpace(step.Detail))
        {
            text.AppendLine(step.Detail);
        }

        if (step.Files.Count > 0)
        {
            text.AppendLine($"Files: {string.Join(", ", step.Files)}");
        }

        string ownStep = text.ToString();
        text.Clear();
        text.AppendLine();
        text.AppendLine(step.Verify is null
            ? "There is no automatic check for this step."
            : parallelGroup
                ? $"After every step in this parallel group has finished editing, the runner checks this step with: {step.Verify}"
                : $"When you stop, your work is checked automatically by running: {step.Verify}");

        return new(role, ownStep, text.ToString());
    }
}

internal sealed record PlanStepPromptData(
    PlanRecord Plan, PlanStep Step, int Attempt, string? LastFailure, string? FileContext = null,
    bool ParallelGroup = false, bool DurableContext = false, string? RetryRoute = null,
    bool WorkerWorkspace = false, string? WorkerMachine = null, string? WorkerPlatform = null,
    string? Brief = null, bool StepGuidance = false, bool FailureInBrief = false)
{
    public PlanStepPromptParts Parts { get; } = PlanStepPromptParts.Create(Plan, Step, ParallelGroup, WorkerWorkspace, WorkerMachine);
}
