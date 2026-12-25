using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>
/// Stops a model from making the same call and getting the same error back, again and again. Measured: plan turns of 17 to
/// 19 minutes in which a small model retried one failing command or edit until its round budget ran out. The third
/// identical failure in a turn gets a short note added to its result ("this is not working, try something else"); the
/// fifth ends the turn, so the runner runs the step's check and the repair loop (see RepairLadder) takes over with fresh
/// information. "The same" means the same tool with the same arguments and the same error text, apart from timings.
/// Errors and explicit no-op results count as no progress. Repeated successful calls are checked within a short window.
/// </summary>
internal static partial class ToolLoopGuard
{
    /// <summary>The repeat count at which the model is told in the result to change approach.</summary>
    public const int NudgeAt = 3;

    /// <summary>The repeat count at which the turn is ended, so the runner's check and repair loop take over.</summary>
    public const int StopAt = 5;
    private const int SuccessfulWindowSize = 10;

    /// <summary>Starts every note the guard adds to a result, so the same failure still counts as the same after one was added.</summary>
    internal const string Marker = "[Fleet loop guard]";

    /// <summary>
    /// Looks at the call that just finished. Repeated no-progress results use the turn-wide rule; repeated successful results
    /// use the recent-call window. Returns the result to give back to the model.
    /// </summary>
    public static object? Apply(FunctionInvocationContext context, object? result, ILogger? logger = null) =>
        WithEditMissRegion(context, ApplyRepeats(context, result, logger));

    private static object? ApplyRepeats(FunctionInvocationContext context, object? result, ILogger? logger)
    {
        if (result?.ToString() is not { } text || context.CallContent is not { } call)
        {
            return result;
        }

        string? note = IsNoProgress(text)
            ? FailureRepeatNote(context, call, text, logger)
            : SuccessNote(context, call, text, logger);
        return note is null ? result : text + note;
    }

    // One call may break both rules. An end of the turn is never replaced, and otherwise the note about all reads says more than the
    // one about this read alone: with four files read in turn, every third read of one is also a fourth repeat of them all.
    private static string? SuccessNote(FunctionInvocationContext context, FunctionCallContent call, string text, ILogger? logger)
    {
        string? sameCall = SuccessRepeatNote(context, call, text, logger);
        return context.Terminate ? sameCall : RereadNote(context, call, text, logger) ?? sameCall;
    }

    // The note for a successful call whose result keeps coming back the same in this turn. The stop also ends the turn.
    private static string? SuccessRepeatNote(FunctionInvocationContext context, FunctionCallContent call, string text, ILogger? logger)
    {
        int successfulRepeats = SuccessfulWindowRepeats(context.Messages, call, text);
        if (successfulRepeats == NudgeAt)
        {
            logger?.LogWarning("Tool {Tool} returned the same successful result {Count} times in one turn; the model is told to change approach.", call.Name, successfulRepeats);
            return $"\n\n{Marker} This exact call has now been made {successfulRepeats} times in this turn with the same result, so nothing is changing. Run the tests with run_command to see what fails, or try a different approach.";
        }

        if (successfulRepeats == StopAt)
        {
            logger?.LogWarning("Tool {Tool} returned the same successful result {Count} times in one turn; the turn ends here.", call.Name, successfulRepeats);
            context.Terminate = true;
            return $"\n\n{Marker} This exact call has now been made {successfulRepeats} times in this turn with the same result, so nothing is changing. Run the tests with run_command to see what fails, or try a different approach.";
        }

        return null;
    }

    // The note for a call that keeps failing the same way in this turn. The stop also ends the turn.
    private static string? FailureRepeatNote(FunctionInvocationContext context, FunctionCallContent call, string text, ILogger? logger)
    {
        int repeats = Repeats(context.Messages, call, text);
        if (repeats == NudgeAt)
        {
            logger?.LogWarning("Tool {Tool} failed the same way {Count} times in one turn; the model is told to change approach.", call.Name, repeats);
            return $"\n\n{Marker} This exact call has now failed the same way {repeats} times in this turn. It is not going to work: " +
                   "read the error again and try a different approach (other arguments, another file, another tool).";
        }

        if (repeats == StopAt)
        {
            logger?.LogWarning("Tool {Tool} failed the same way {Count} times in one turn; the turn ends here.", call.Name, repeats);
            context.Terminate = true;
            return $"\n\n{Marker} This exact call has now failed the same way {repeats} times in this turn, so the turn ends here. " +
                   "The fleet will run the step's check and tell you what it prints.";
        }

        return null;
    }
}
