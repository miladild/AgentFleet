using System.Collections.Concurrent;

namespace AgentFleet;

/// <summary>
/// The type-check hint last sent to each step, and how many times in a row the same text was sent. It lives as long as the
/// runner and is not cleared at the end of a run.
/// </summary>
internal sealed class RepeatedHintLimiter
{
    /// <summary>How many times in a row a step is sent the same type errors. Measured: one hint went out in 14 of 16 rounds and was never acted on.</summary>
    internal const int MaxIdenticalHints = 3;

    private readonly ConcurrentDictionary<string, (string Text, int Sent)> _last = new(StringComparer.Ordinal);

    /// <summary>Whether a hint is sent, and how many times the same text had gone out in a row before this one.</summary>
    internal readonly record struct Decision(bool Send, int SentBefore);

    /// <summary>Whether the last hint sent for the step contains the given words.</summary>
    public bool LastHintContains(string planId, int stepId, string words) =>
        _last.TryGetValue(KeyOf(planId, stepId), out (string Text, int Sent) last) && last.Text.Contains(words, StringComparison.Ordinal);

    /// <summary>Forgets the last hint sent for the step, so its count starts again.</summary>
    public void Reset(string planId, int stepId) => _last.TryRemove(KeyOf(planId, stepId), out _);

    /// <summary>
    /// Decides whether a hint is sent. The same text is sent at most MaxIdenticalHints times in a row for a step; after
    /// that it is not sent and the count is kept. A changed hint is sent and starts the count again.
    /// </summary>
    public Decision Consider(string planId, int stepId, string hint)
    {
        string key = KeyOf(planId, stepId);
        int sent = _last.TryGetValue(key, out (string Text, int Sent) last) && string.Equals(last.Text, hint, StringComparison.Ordinal) ? last.Sent : 0;
        if (sent >= MaxIdenticalHints)
        {
            return new Decision(Send: false, SentBefore: sent);
        }

        _last[key] = (hint, sent + 1);
        return new Decision(Send: true, SentBefore: sent);
    }

    private static string KeyOf(string planId, int stepId) => $"{planId}/{stepId}";
}
