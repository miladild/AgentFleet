using System.Text;

namespace AgentFleet;

/// <summary>Adds the retry notes, the repair brief and the action instruction to a step's prompt, for a step that continues earlier work.</summary>
internal sealed class PlanContinuationContextProvider() : PlanStepPromptProvider(consumesContext: true)
{
    /// <summary>Places this text at the end of the prompt, after the parts that came before it.</summary>
    protected override int Offset(PlanStepPromptData data, string text) => text.Length;

    /// <summary>Renders the retry route, the last failure, the brief, the durable-record note and the action instruction.</summary>
    protected override string Render(PlanStepPromptData data)
    {
        PlanRecord plan = data.Turn.Plan;
        PlanStep step = data.Turn.Step;
        int attempt = data.Turn.Attempt;
        string? lastFailure = data.Turn.LastFailure;
        bool parallelGroup = data.Options.ParallelGroup;
        bool durableContext = data.Options.DurableContext;
        string? retryRoute = data.Repair.RetryRoute;
        string? brief = data.Repair.Brief;
        var text = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(retryRoute))
        {
            text.AppendLine();
            text.AppendLine(retryRoute);
        }

        if (!string.IsNullOrWhiteSpace(lastFailure))
        {
            AppendRetryGuidance(text, data.Turn, lastFailure, data.Repair.FailureInBrief);
        }

        if (!string.IsNullOrWhiteSpace(brief))
        {
            text.AppendLine();
            text.Append(brief);
        }

        if (durableContext)
        {
            AppendDurableContextNote(text);
        }

        text.AppendLine();
        text.AppendLine(ActionInstruction(step, parallelGroup));
        text.AppendLine();
        text.AppendLine(ActFirst);
        text.AppendLine(PlanMarker.Marker(plan.Id));
        return text.ToString();
    }

    // The durable record of the plan: what a system message lists, and the tools that write to it and read it.
    private static void AppendDurableContextNote(StringBuilder text)
    {
        text.AppendLine();
        text.AppendLine("The fleet keeps a durable record of this plan. A system message lists what earlier steps decided, handed over and produced; " +
            "if it flags a file as CHANGED or MISSING, read that file again before relying on it. If you make a choice that later steps must " +
            "follow (a library, a file layout, a naming rule, an interface), call record_decision once so they receive it. " +
            "search_context finds anything said or done earlier in this plan.");
    }

    // What the model is told about an earlier attempt that did not pass: the failure, where it points, and the hints for it.
    private static void AppendRetryGuidance(StringBuilder text, PlanStepTurn turn, string lastFailure, bool failureInBrief)
    {
        PlanRecord plan = turn.Plan;
        PlanStep step = turn.Step;
        int attempt = turn.Attempt;
        string before = attempt > 1
            ? $"Attempt {attempt}. The previous attempt did not pass."
            : "This step was tried before and did not pass, and the plan stopped here; the user has asked for another go.";
        text.AppendLine();
        if (failureInBrief)
        {
            text.AppendLine($"{before} What the check printed is in the last section of the notes below.");
        }
        else
        {
            text.AppendLine(attempt > 1 ? $"{before} What went wrong:" : $"{before} What went wrong the last time:");
            text.AppendLine(lastFailure);
        }

        if (FailureLocation.Describe(lastFailure, plan, step) is { } where)
        {
            text.AppendLine(where);
        }

        text.AppendLine("Look at what is already on disk (read_file, list_directory) and fix the cause instead of starting over. " +
            "The cause can be in a file an earlier step wrote: if the output points there, fix that file too.");
        foreach (string hint in RetryHints(step, lastFailure))
        {
            text.AppendLine(hint);
        }

        foreach (string hint in FailureHints.ForPrompt(lastFailure, plan.WorkingDirectory))
        {
            text.AppendLine(hint);
        }
    }

    // Measured: a small worker whose check already passed spent ten minutes creating, editing and deleting a file no
    // step named. Where to stop, and what to leave alone, is said outright.
    private static string ActionInstruction(PlanStep step, bool parallelGroup)
    {
        const string stayInScope = "Only create or change the files this step names, and a file the check's output points to; nothing else. ";
        return parallelGroup
            ? "Use your tools to make only this step's changes. This step is running at the same time as independent steps " +
              "on other machines; do not run project-wide checks or the verify command while those edits are in progress. " +
              stayInScope +
              "The runner waits until every group member finishes, then runs the checks. Follow the plan exactly and reply " +
              "with one short sentence saying what you changed."
            : "Use your tools to do the work: prefer edit_file for existing files, write_file for new ones, run_command to try things. " +
              "Follow the plan exactly, including the framework or library it names. " + stayInScope +
              (step.Verify is null
                  ? "When you are finished, reply with one short sentence saying what you did."
                  : "Run the check yourself with run_command before you finish, so you see what the fleet will see. As soon as it " +
                    "passes, stop: reply with one short sentence saying what you did.");
    }
}
