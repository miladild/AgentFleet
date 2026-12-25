using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>
/// Notices a model that reads the same files in circles. A conversation that outgrows the model's window is sent without its older
/// results, so a model that reads one file more forgets the first one, reads that again, and so on. Measured over a week of plan
/// runs: four of ten reads fetched a file that the model had read before and that nothing had changed since. A circle of eight files
/// never repeats one call often enough for <see cref="NudgeAt"/>, so the repeats of all files are counted together here.
/// </summary>
internal static partial class ToolLoopGuard
{
    /// <summary>After this many repeated reads, and after every so many more, the model is told to go on with what it has.</summary>
    public const int RereadNudgeEvery = 4;

    /// <summary>The number of repeated reads that ends the turn, so the runner's check and repair loop take over.</summary>
    public const int RereadStopAt = 12;

    private const string ReadToolName = "read_file";

    // The note for a read that returned what an earlier read of this turn returned already, with no edit in between.
    private static string? RereadNote(FunctionInvocationContext context, FunctionCallContent call, string text, ILogger? logger)
    {
        int rereads = call.Name == ReadToolName ? Rereads(context.Messages, call, text) : 0;
        if (rereads == 0 || (rereads < RereadStopAt && rereads % RereadNudgeEvery != 0)) // Reads made side by side may pass the limit in one go.
        {
            return null;
        }

        logger?.LogWarning("The model read files again that had not changed, {Count} times in one turn.", rereads);
        string note = $"\n\n{Marker} {rereads} reads in this turn fetched a text again that you had read before and that has not changed. " +
            "Your window holds only the latest results, so reading everything once more does not help.";
        if (rereads < RereadStopAt)
        {
            return note + " Go on with what you have now: make the next change or give your answer, and after that read only the lines you need (startLine, endLine).";
        }

        context.Terminate = true;
        return note + " The turn ends here.";
    }

    /// <summary>
    /// How many reads of this turn, since the last edit that worked, returned the same text as an earlier one, counting the read that
    /// just finished. 0 when that one is new.
    /// </summary>
    public static int Rereads(IEnumerable<ChatMessage> messages, FunctionCallContent call, string result)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int rereads = 0;
        foreach ((FunctionCallContent earlier, string? answer) in AnsweredCalls(messages))
        {
            if (answer is null || IsNoProgress(answer))
            {
                continue;
            }

            if (StepToolActivity.IsEdit(earlier.Name))
            {
                seen.Clear();
                rereads = 0;
            }
            else if (earlier.Name == ReadToolName && !seen.Add(ReadKey(earlier, answer)))
            {
                rereads++;
            }
        }

        return seen.Contains(ReadKey(call, result)) ? rereads + 1 : 0;
    }

    private static string ReadKey(FunctionCallContent call, string text) => $"{KeyOf(call)}:{Normalise(text)}";
}
