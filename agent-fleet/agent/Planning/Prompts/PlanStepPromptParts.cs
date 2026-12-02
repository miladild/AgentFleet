using System.Text;

namespace AgentFleet;

/// <summary>The three parts of a step's prompt: the role line, the step's own text and the check that follows it.</summary>
/// <param name="Role">The opening line that says who the model is and where it works.</param>
/// <param name="Step">The step's title, detail and files.</param>
/// <param name="Check">What the runner will check when the model stops.</param>
internal sealed record PlanStepPromptParts(string Role, string Step, string Check)
{
    /// <summary>The whole prompt: the role, the step and the check, in that order.</summary>
    public string Text => Role + Step + Check;

    /// <summary>Builds the three parts of a step's prompt for the machine and workspace the step runs in.</summary>
    /// <param name="plan">The plan the step belongs to.</param>
    /// <param name="step">The step being carried out.</param>
    /// <param name="parallelGroup">Whether the step runs beside others in a parallel group, so its check runs after they all finish.</param>
    /// <param name="workerWorkspace">Whether the step runs in a worker's isolated workspace rather than on the user's machine.</param>
    /// <param name="workerMachine">The worker's name for the prompt, or null when none is known.</param>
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

/// <summary>The inputs a step's prompt is built from, and the prompt parts built from them.</summary>
internal sealed record PlanStepPromptData(PlanStepTurn Turn, PlanStepWorker Worker, PlanStepRepair Repair, PlanStepOptions Options)
{
    /// <summary>The prompt parts, built once from the turn, worker and options.</summary>
    public PlanStepPromptParts Parts { get; } = PlanStepPromptParts.Create(Turn.Plan, Turn.Step, Options.ParallelGroup, Worker.InWorkspace, Worker.Machine);
}
