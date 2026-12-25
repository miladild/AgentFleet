using System.Text;

namespace AgentFleet;

/// <summary>
/// What a repair message is about: the check's failure in its round. The packet, the handover and the undone round are
/// said with it when they apply.
/// </summary>
/// <param name="Failure">The check's output, or the failure text when there is no packet.</param>
/// <param name="Round">The round the message is for.</param>
/// <param name="Packet">The context packet (see ContextPacket): said first, with the check's output in its last section and the undone round in its note.</param>
/// <param name="Handover">Said first when a more capable model has just taken over the conversation.</param>
/// <param name="Rollback">Said instead of the comparison with the round before when that round was undone.</param>
/// <param name="KnownHints">Hints for well-known failure signatures in the output (see KnownFailureHints), said with the other hints.</param>
internal sealed record RepairSubject(
    string Failure,
    int Round,
    string? Packet = null,
    string? Handover = null,
    RollbackNote? Rollback = null,
    IReadOnlyList<string>? KnownHints = null);

/// <summary>How the failing checks changed between the round before and this one.</summary>
/// <param name="PreviousFailing">The failing names after the round before this one (empty when there was none, or no names).</param>
/// <param name="CurrentFailing">The failing names now.</param>
/// <param name="SameOutput">The check printed what it printed after the round before.</param>
/// <param name="ChangedFiles">The files the last round changed; null when that could not be told.</param>
internal sealed record RoundComparison(
    IReadOnlyList<string> PreviousFailing,
    IReadOnlyList<string> CurrentFailing,
    bool SameOutput,
    IReadOnlyList<string>? ChangedFiles);

/// <summary>The words the runner says to a model between rounds, and the brief a fresh conversation starts from.</summary>
internal static partial class RepairMessages
{
    /// <summary>How many earlier rounds a fresh conversation is told about.</summary>
    internal const int BriefRounds = 9;

    /// <summary>How many earlier rounds the brief tells about when the model has a small context window.</summary>
    internal const int SmallWindowRounds = 4;

    private const int MaxListed = 8;

    /// <summary>The failing names a stored failure signature holds (none when it is only a hash of the output).</summary>
    public static IReadOnlyList<string> FailingNames(string? signature) =>
        string.IsNullOrWhiteSpace(signature) || signature.StartsWith("sha256:", StringComparison.Ordinal)
            ? []
            : signature.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>
    /// Whether a round was refused although the step's check passed: a rule of the runner or a reviewer wants something more. What the
    /// round gets back says so in its first words (see StepAcceptance and StepReview.RejectionMessage).
    /// </summary>
    internal static bool RefusedAfterPass(string? failure) =>
        failure is not null && (failure.StartsWith("The check passed", StringComparison.Ordinal) || failure.StartsWith("Not accepted: a reviewer", StringComparison.Ordinal));

    /// <summary>
    /// The message that goes into the conversation the model already has, after the approved check failed or the step was refused. The first
    /// prompt is not sent again: the model has it, and everything it did since. What changed since the round before is
    /// said in a stable form (names fixed, names new, files changed) so the model can see whether it is getting closer.
    /// </summary>
    /// <param name="plan">The plan the step belongs to.</param>
    /// <param name="step">The step whose check failed.</param>
    /// <param name="subject">What the message is about (see RepairSubject).</param>
    /// <param name="comparison">How the checks changed since the round before (see RoundComparison).</param>
    public static string Build(
        PlanRecord plan,
        PlanStep step,
        RepairSubject subject,
        RoundComparison comparison)
    {
        var (failure, round, packet, handover, rollback, knownHints) = subject;
        var (previousFailing, currentFailing, sameOutput, changedFiles) = comparison;
        var text = new StringBuilder();
        AppendHandover(text, handover);
        AppendFailure(text, step, round, failure, packet);
        AppendLocation(text, plan, step, failure);
        AppendRollback(text, rollback);
        AppendChanges(text, ChangesSinceLastRound(previousFailing, currentFailing, sameOutput, changedFiles, rollback));
        AppendHints(text, plan, step, failure);
        foreach (string hint in knownHints ?? [])
        {
            AppendParagraph(text, hint);
        }

        AppendClosing(text, plan, step, RefusedAfterPass(failure));
        return text.ToString();
    }

    // The handover, said first when a more capable model has just taken over, then a blank line.
    private static void AppendHandover(StringBuilder text, string? handover)
    {
        if (!string.IsNullOrWhiteSpace(handover))
        {
            text.AppendLine(handover);
            text.AppendLine();
        }
    }

    private static void AppendLocation(StringBuilder text, PlanRecord plan, PlanStep step, string failure)
    {
        // A refusal names its places itself, and nothing failed there.
        if (!RefusedAfterPass(failure) && FailureLocation.Describe(failure, plan, step) is { } where)
        {
            AppendParagraph(text, where);
        }
    }

    private static void AppendRollback(StringBuilder text, RollbackNote? rollback)
    {
        if (rollback is not null)
        {
            AppendParagraph(text, RollbackSentence(rollback));
        }
    }

    private static void AppendChanges(StringBuilder text, IReadOnlyList<string> changes)
    {
        if (changes.Count == 0)
        {
            return;
        }

        AppendParagraph(text, "Since your last round:");
        foreach (string change in changes)
        {
            text.AppendLine($"- {change}");
        }
    }

    // A blank line, then a paragraph of the message.
    private static void AppendParagraph(StringBuilder text, string paragraph)
    {
        text.AppendLine();
        text.AppendLine(paragraph);
    }

    /// <summary>The check's output (or the context packet that holds it) and what the round has to do about it.</summary>
    private static void AppendFailure(StringBuilder text, PlanStep step, int round, string failure, string? packet)
    {
        (string state, string what) = step.Verify is null ? ("the step is not finished yet.", "What went wrong")
            : RefusedAfterPass(failure) ? ($"the approved check `{step.Verify}` passes, but the step is not accepted yet.", "What is still to do")
            : ($"the approved check did not pass yet. The fleet runs it for you with `{step.Verify}`.", "What it printed");
        if (!string.IsNullOrWhiteSpace(packet))
        {
            text.AppendLine(packet.TrimEnd());
            text.AppendLine();
            text.AppendLine($"Round {round}: {state} {what} is in the last section above.");
        }
        else
        {
            text.AppendLine($"Round {round}: {state} {what}:");
            text.AppendLine(string.IsNullOrWhiteSpace(failure) ? "(no output)" : failure);
        }
    }

    /// <summary>The retry hints the runner gives for this failure, then the hints about undefined names and shared temp files.</summary>
    private static void AppendHints(StringBuilder text, PlanRecord plan, PlanStep step, string failure)
    {
        foreach (string hint in PlanStepPromptProvider.RetryHints(step, failure))
        {
            AppendParagraph(text, hint);
        }

        foreach (string hint in FailureHints.ForPrompt(failure, plan.WorkingDirectory))
        {
            AppendParagraph(text, hint);
        }
    }

    /// <summary>The last lines of the message: act now, and the plan marker the runner uses to find the conversation again.</summary>
    private static void AppendClosing(StringBuilder text, PlanRecord plan, PlanStep step, bool refusedAfterPass)
    {
        text.AppendLine();
        text.AppendLine(refusedAfterPass
            ? "Do what it asks, in the files on disk (read_file, list_directory). The check has to go on passing: run it yourself with run_command before you finish. " +
              "Then stop: reply with one short sentence saying what you did."
            : "Look at what is on disk (read_file, list_directory), fix the cause this output shows, and change a file: a round that changes nothing cannot make the check pass. " +
              (step.Verify is null
                  ? "When you are finished, reply with one short sentence saying what you did."
                  : "Run the check yourself with run_command before you finish, and as soon as it passes, stop: reply with one short sentence saying what you did."));
        text.AppendLine();
        text.AppendLine(PlanStepPromptProvider.ActFirst);
        text.AppendLine(PlanMarker.Marker(plan.Id));
    }

    private static string List(IReadOnlyList<string> items) =>
        items.Count <= MaxListed
            ? string.Join(", ", items)
            : $"{string.Join(", ", items.Take(MaxListed))} and {items.Count - MaxListed} more";
}
