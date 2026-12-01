using Microsoft.Extensions.AI;

namespace AgentFleet;

// Shortening a conversation that is too long for the model's window: the oldest tool calls leave with their results,
// and the output and follow-ups that stay are cut down, keeping the task and the latest turns.
internal sealed partial class ContextSizeChatClient
{
    /// <summary>
    /// A conversation cut to fit the window from the middle, not the start. Past the window Ollama drops messages from
    /// the start, and the task goes first (measured: a plan step on the hub grew to about 50000 tokens in 34 tool
    /// rounds, lost its task and went round in circles). Here the oldest tool calls go, each with its results, and the
    /// output and follow-ups that stay are shortened, until it fits; the system instructions, the first user message (the
    /// task), the newest check follow-up of a plan step and the latest turns stay whole. A call that stays is never changed:
    /// a model copies the shape of the calls it sees (measured: with an old write_file shown without its content or with a
    /// placeholder in it, a worker's next write_file had no content or the placeholder as its content, 15 times in 15). The
    /// caller's list is not changed.
    /// </summary>
    internal static IReadOnlyList<ChatMessage> FitToWindow(IReadOnlyList<ChatMessage> messages, ChatOptions? options, int budgetTokens, double scale)
    {
        if (EstimateTokens(messages, options) * scale <= budgetTokens)
        {
            return messages;
        }

        List<ChatMessage> fitted = [.. messages];
        int task = fitted.FindIndex(message => message.Role == ChatRole.User);
        // The newest check follow-up says what is still failing, and nothing newer replaces it, so it stays whole like the task.
        int latest = fitted.FindLastIndex(message => message.Role == ChatRole.User && PlanMarker.FindMarkerId(message.Text) is not null);
        FitState state = new(fitted, new bool[fitted.Count], ResultsEnds(fitted), task, latest, options, scale, budgetTokens);

        // The latest turns can hold whole files (measured: a retry on the hub stayed at 29000 of its 28672 tokens after
        // every older turn was shortened, because its last turns wrote a file and read it back). The older of those go
        // too when the older ones are not enough, but never the last call and its result, which the model is acting on.
        if (!ShortenUntilItFits(state, 0, fitted.Count - KeepRecentMessages, ShortenStep))
        {
            ShortenUntilItFits(state, Math.Max(0, fitted.Count - KeepRecentMessages), fitted.Count - 2, 1);
        }

        return fitted.Where((_, index) => !state.Gone[index]).ToList();
    }

    // What one fitting pass works on: the conversation being shortened, which turns are already gone, and the turns that stay whole.
    private sealed record FitState(List<ChatMessage> Fitted, bool[] Gone, int[] ResultsEnd, int TaskIndex, int LatestIndex,
        ChatOptions? Options, double Scale, int BudgetTokens);

    // The turns older than a boundary go or are shortened, and the boundary only stops at a multiple of ShortenStep:
    // between two such steps the oldest part of the conversation reaches the model unchanged, so Ollama keeps its work on it.
    private static bool ShortenUntilItFits(FitState state, int from, int to, int step)
    {
        List<ChatMessage> fitted = state.Fitted;
        for (int index = from; index < to; index++)
        {
            if (!state.Gone[index] && index != state.TaskIndex && index != state.LatestIndex && fitted[index].Role != ChatRole.System)
            {
                if (state.ResultsEnd[index] >= 0)
                {
                    // A call and its results go together, or not at all.
                    if (state.ResultsEnd[index] < to)
                    {
                        Array.Fill(state.Gone, true, index, state.ResultsEnd[index] - index + 1);
                    }
                }
                else if (Shortened(fitted[index]) is { } shorter)
                {
                    fitted[index] = shorter;
                }
            }

            bool boundary = (index + 1) % step == 0 || index == to - 1;
            if (boundary && EstimateTokens(fitted.Where((_, at) => !state.Gone[at]).ToList(), state.Options) * state.Scale <= state.BudgetTokens)
            {
                return true;
            }
        }

        return false;
    }

    // For the message that holds tool calls: the index of the last message that answers them; -1 for any other message.
    private static int[] ResultsEnds(List<ChatMessage> messages)
    {
        int[] ends = new int[messages.Count];
        Array.Fill(ends, -1);
        for (int index = 0; index < messages.Count; index++)
        {
            if (messages[index].Role != ChatRole.Assistant || !messages[index].Contents.Any(content => content is FunctionCallContent))
            {
                continue;
            }

            int last = index;
            while (last + 1 < messages.Count && messages[last + 1].Role == ChatRole.Tool && messages[last + 1].Contents.Any(content => content is FunctionResultContent))
            {
                last++;
            }

            ends[index] = last > index ? last : -1;
        }

        return ends;
    }

    /// <summary>
    /// How many messages the shortened part of a conversation grows by at a time. Ollama keeps its work on the start of a
    /// prompt only while that start is unchanged (measured on a 15000-token prompt: the same prompt again took 0.2 s, with
    /// text added at its end 2 s, with one word changed near its start 28 s). Shortened one message at a time, the start
    /// changed at every call and a worker re-read nearly all of its window each time; in steps, only every few calls.
    /// </summary>
    internal const int ShortenStep = 8;

    private const int LongPart = 400;

    /// <summary>What stands in for shortened tool output; no tool may write it into a file (see WorkspaceTools).</summary>
    internal const string RemovedMarker = "[the rest was removed to keep this conversation inside the model's window]";

    private const string Removed = " " + RemovedMarker;

    private static ChatMessage? Shortened(ChatMessage message)
    {
        bool changed = false;
        var contents = new List<AIContent>(message.Contents.Count);
        foreach (AIContent content in message.Contents)
        {
            switch (content)
            {
                case FunctionResultContent result when result.Result?.ToString() is { Length: > LongPart } text:
                    contents.Add(new FunctionResultContent(result.CallId, text[..200] + Removed));
                    changed = true;
                    break;
                case TextContent text when message.Role == ChatRole.Assistant && text.Text is { Length: > 4 * LongPart }:
                    contents.Add(new TextContent(text.Text[..LongPart] + Removed));
                    changed = true;
                    break;
                // The check output of an earlier round of a plan step, sent back to the model as a follow-up message: the newer
                // rounds say what is still failing, so the old text can go. (FitToWindow never passes the task, the first user
                // message, or the newest such follow-up, which stays whole; neither is anyone's own message in a chat. Only an
                // older follow-up that carries a plan's marker is shortened here.)
                case TextContent text when message.Role == ChatRole.User && text.Text is { Length: > 4 * LongPart } &&
                                           PlanMarker.FindMarkerId(text.Text) is not null:
                    contents.Add(new TextContent(text.Text[..(2 * LongPart)] + Removed));
                    changed = true;
                    break;
                default:
                    contents.Add(content);
                    break;
            }
        }

        return changed
            ? new ChatMessage(message.Role, contents) { AuthorName = message.AuthorName, MessageId = message.MessageId, AdditionalProperties = message.AdditionalProperties }
            : null;
    }
}
