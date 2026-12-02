using System.Text;

namespace AgentFleet;

/// <summary>
/// The plan's Markdown copy: the header, goal, diagram and steps, as a person reads a plan file.
/// </summary>
internal static partial class PlanDocuments
{
    /// <summary>
    /// The plan as the Markdown text a person reads: header, goal, diagram and steps, ending with one newline.
    /// </summary>
    public static string ToMarkdown(PlanRecord plan)
    {
        var text = new StringBuilder();
        AppendMarkdownHeader(text, plan);
        AppendMarkdownGoal(text, plan);
        AppendMarkdownDiagram(text, plan);
        AppendMarkdownSteps(text, plan);

        return text.ToString().TrimEnd() + "\n";
    }

    private static void AppendMarkdownHeader(StringBuilder text, PlanRecord plan)
    {
        text.AppendLine($"# {plan.Title}");
        text.AppendLine();
        text.AppendLine($"Status: {plan.Status.Replace('-', ' ')}. {PlanMarker.Marker(plan.Id)}");
        if (plan.WorkingDirectory is not null)
        {
            text.AppendLine($"Working directory: `{plan.WorkingDirectory}`");
        }

        text.AppendLine($"Recovery scope: {(PlanRecoveryScope.AllowsHubRescue(plan.RecoveryScope) ? "hub model rescue allowed after worker failure" : "worker only")}");
        text.AppendLine($"A parked step is retried automatically: {(PlanAutoRetry.For(plan) is var retries and > 0 ? $"up to {retries} time{(retries == 1 ? string.Empty : "s")}" : "never")}");
        text.AppendLine($"Second opinion: {(PlanSecondOpinion.IsOn(plan) ? "a model that did not write the code reads each step before it is accepted" : "off")}");
        if (plan.RunDeadlineUtc is { } deadline)
        {
            text.AppendLine($"Run deadline: {Local(deadline)}.");
        }

        if (plan.ExportedPlanPath is not null)
        {
            text.AppendLine($"Exported copy: `{plan.ExportedPlanPath}`");
        }
    }

    private static void AppendMarkdownGoal(StringBuilder text, PlanRecord plan)
    {
        text.AppendLine();
        text.AppendLine("## Goal");
        text.AppendLine(string.IsNullOrWhiteSpace(plan.Goal) ? "(none given)" : plan.Goal);

        AppendList(text, "Assumptions", plan.Assumptions);
        AppendList(text, "Open questions", plan.OpenQuestions);
        AppendList(text, "Risks", plan.Risks);
        AppendRequirements(text, plan.Requirements);
    }

    private static void AppendMarkdownDiagram(StringBuilder text, PlanRecord plan)
    {
        if (plan.Diagram is not null)
        {
            text.AppendLine();
            text.AppendLine("## Diagram");
            text.AppendLine("```mermaid");
            text.AppendLine(plan.Diagram);
            text.AppendLine("```");
        }

        if (plan.DiagramNote is not null)
        {
            text.AppendLine();
            text.AppendLine($"_{plan.DiagramNote}_");
        }
    }

    private static void AppendMarkdownSteps(StringBuilder text, PlanRecord plan)
    {
        text.AppendLine();
        text.AppendLine("## Steps");
        foreach (PlanStep step in plan.Steps)
        {
            AppendMarkdownStep(text, plan, step);
        }
    }

    private static void AppendMarkdownStep(StringBuilder text, PlanRecord plan, PlanStep step)
    {
        string box = step.Status switch
        {
            StepStatus.Done => "[x]",
            StepStatus.Failed or StepStatus.Parked => "[!]",
            StepStatus.Running => "[~]",
            _ => "[ ]"
        };
        string machine = step.Machine is null ? string.Empty : $", machine: {step.Machine}";
        text.AppendLine($"- {box} **{step.Id}. {step.Title}** ({step.Tier}{machine})");
        if (step.Kind is not null) text.AppendLine($"  - Kind: {step.Kind}");
        if (!string.IsNullOrWhiteSpace(step.Detail))
        {
            text.AppendLine($"  - {step.Detail.ReplaceLineEndings(" ")}");
        }

        if (step.Files.Count > 0)
        {
            text.AppendLine($"  - Files: {string.Join(", ", step.Files.Select(file => $"`{file}`"))}");
        }

        if (step.ParallelGroup is not null)
        {
            text.AppendLine($"  - Parallel group: `{step.ParallelGroup}` (runs alongside consecutive steps with the same label when safe)");
        }

        AppendMarkdownDependencies(text, plan, step);
        AppendMarkdownStepChoices(text, plan, step);
    }

    private static void AppendMarkdownDependencies(StringBuilder text, PlanRecord plan, PlanStep step)
    {
        // Only what differs from the chain is worth a line.
        List<PlanStep> unspecified = plan.Steps.Select(candidate => candidate with { DependsOn = null }).ToList();
        if (step.DependsOn is { Count: > 0 } declared && !declared.SequenceEqual(PlanGraph.DependenciesOf(unspecified, step with { DependsOn = null })))
        {
            text.AppendLine($"  - Depends on: {string.Join(", ", declared.Select(id => $"step {id}"))}");
        }
    }

    private static void AppendMarkdownStepChoices(StringBuilder text, PlanRecord plan, PlanStep step)
    {
        // A step's own choices, when it has any, as the plan file would write them.
        if (step.AutoRetries is { } stepRetries)
        {
            text.AppendLine($"  - Retries: {stepRetries}");
        }

        if (step.Rescue is not null)
        {
            text.AppendLine($"  - Rescue: {step.Rescue}");
        }

        if (step.Review is not null)
        {
            text.AppendLine($"  - Review: {step.Review}");
        }

        if (step.Verify is not null)
        {
            text.AppendLine($"  - {(step.Id == plan.Steps[^1].Id ? "Runner final validation" : "Verify")}: `{step.Verify}`");
        }

        if (step.OriginalVerify is not null)
        {
            text.AppendLine($"  - Check changed by the fleet: it was `{step.OriginalVerify}`");
        }

        text.AppendLine($"  - Backend restart: {(step.RetrySafe ? "this local step may resume automatically" : "pause for review before retrying")}");

        if (!string.IsNullOrWhiteSpace(step.Note))
        {
            text.AppendLine($"  - Note: {step.Note.ReplaceLineEndings(" ")}");
        }
    }

    private static void AppendList(StringBuilder text, string heading, IReadOnlyList<string> items)
    {
        if (items.Count == 0)
        {
            return;
        }

        text.AppendLine();
        text.AppendLine($"## {heading}");
        foreach (string item in items)
        {
            text.AppendLine($"- {item}");
        }
    }

    private static void AppendRequirements(StringBuilder text, IReadOnlyList<PlanRequirement>? requirements)
    {
        if (requirements is not { Count: > 0 })
        {
            return;
        }

        text.AppendLine();
        text.AppendLine("## Requirements");
        foreach (PlanRequirement requirement in requirements)
        {
            text.AppendLine($"- {requirement.Id}: {requirement.Text}");
            text.AppendLine($"  Covered by: {(requirement.CoveredBy.Count == 0 ? "no test yet" : string.Join(", ", requirement.CoveredBy))}");
        }
    }
}
