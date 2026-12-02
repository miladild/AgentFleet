using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>
/// Counts how many calls in the current turn got the same no-progress result from the same tool and arguments, so
/// the guard can stop a loop.
/// </summary>
internal static partial class ToolLoopGuard
{
    /// <summary>
    /// How many calls of this turn (everything after the latest user message) came back with this same no-progress result from
    /// the same tool and arguments, counting the call that just finished.
    /// </summary>
    public static int Repeats(IEnumerable<ChatMessage> messages, FunctionCallContent call, string result)
    {
        ChatMessage[] list = messages.ToArray();
        int start = Array.FindLastIndex(list, message => message.Role == ChatRole.User) + 1;

        // Each result belongs to the call it answers. Call ids are the hint, not the rule: a provider may give none, or the
        // same one every time, so a result that finds no call by id belongs to the oldest call still waiting for its answer.
        var waiting = new List<FunctionCallContent>();
        var failures = new List<(string Key, string Error)>();
        for (int index = start; index < list.Length; index++)
        {
            foreach (AIContent content in list[index].Contents)
            {
                if (content is FunctionCallContent earlier)
                {
                    waiting.Add(earlier);
                }
                else if (content is FunctionResultContent answer)
                {
                    FunctionCallContent? answered = waiting.FirstOrDefault(candidate => string.Equals(candidate.CallId, answer.CallId, StringComparison.Ordinal))
                        ?? waiting.FirstOrDefault();
                    if (answered is null)
                    {
                        continue;
                    }

                    waiting.Remove(answered);
                    if (answer.Result?.ToString() is { } text && IsNoProgress(text))
                    {
                        failures.Add((KeyOf(answered), Normalise(text)));
                    }
                }
            }
        }

        string key = KeyOf(call);
        string error = Normalise(result);
        return failures.Count(failure => string.Equals(failure.Key, key, StringComparison.Ordinal) &&
            string.Equals(failure.Error, error, StringComparison.Ordinal)) + 1;
    }

    /// <summary>Counts matching successful calls among the last ten calls in this turn, including the current call.</summary>
    public static int SuccessfulWindowRepeats(IEnumerable<ChatMessage> messages, FunctionCallContent call, string result)
    {
        var calls = AnsweredCalls(messages);

        // The invocation framework may include the current, still-unanswered call in Messages.
        int current = calls.FindLastIndex(item => item.Result is null && string.Equals(item.Call.CallId, call.CallId, StringComparison.Ordinal));
        if (current >= 0) calls.RemoveAt(current);

        string key = KeyOf(call);
        string normalized = Normalise(result);
        return calls.TakeLast(SuccessfulWindowSize - 1).Count(item => item.Result is { } previous &&
            string.Equals(KeyOf(item.Call), key, StringComparison.Ordinal) &&
            string.Equals(Normalise(previous), normalized, StringComparison.Ordinal)) + 1;
    }

    // Every call of this turn in order, with the text it got back; the result is null while the call is still waiting for its answer.
    private static List<(FunctionCallContent Call, string? Result)> AnsweredCalls(IEnumerable<ChatMessage> messages)
    {
        ChatMessage[] list = messages.ToArray();
        int start = Array.FindLastIndex(list, message => message.Role == ChatRole.User) + 1;
        var calls = new List<(FunctionCallContent Call, string? Result)>();
        var waiting = new List<int>();
        for (int index = start; index < list.Length; index++)
        {
            foreach (AIContent content in list[index].Contents)
            {
                if (content is FunctionCallContent earlier)
                {
                    calls.Add((earlier, null));
                    waiting.Add(calls.Count - 1);
                }
                else if (content is FunctionResultContent answer)
                {
                    int pending = waiting.FindIndex(candidate => string.Equals(calls[candidate].Call.CallId, answer.CallId, StringComparison.Ordinal));
                    if (pending < 0) pending = 0;
                    if (waiting.Count == 0) continue;
                    int callIndex = waiting[pending];
                    waiting.RemoveAt(pending);
                    calls[callIndex] = (calls[callIndex].Call, answer.Result?.ToString());
                }
            }
        }

        return calls;
    }
}
