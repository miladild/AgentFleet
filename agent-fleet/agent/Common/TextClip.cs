namespace AgentFleet;

/// <summary>
/// Cuts text to a character limit and marks the cut, so every prompt, log and record clips the same way.
/// </summary>
internal static class TextClip
{
    /// <summary>
    /// Returns the text unchanged when it fits the limit, otherwise the first <paramref name="limit"/> characters
    /// followed by <paramref name="suffix"/>.
    /// </summary>
    /// <param name="text">The text to clip.</param>
    /// <param name="limit">The longest length the text may keep before the cut.</param>
    /// <param name="suffix">Appended after a cut; the empty string appends nothing.</param>
    /// <param name="suffixInsideLimit">When true, the suffix counts towards the limit, so the kept part is shorter.</param>
    /// <param name="trimEnd">When true, trailing whitespace of the kept part is removed before the suffix.</param>
    /// <returns>The unchanged text, or the clipped text with its suffix.</returns>
    internal static string Cut(string text, int limit, string suffix = "...", bool suffixInsideLimit = false, bool trimEnd = false)
    {
        if (text.Length <= limit)
        {
            return text;
        }

        int keep = suffixInsideLimit ? limit - suffix.Length : limit;
        string head = text[..keep];
        return (trimEnd ? head.TrimEnd() : head) + suffix;
    }

    /// <summary>
    /// Keeps the first <paramref name="head"/> and the last <paramref name="tail"/> characters of a text that is longer
    /// than both together, joined by a marker that says what was left out.
    /// </summary>
    /// <param name="text">The text to shorten.</param>
    /// <param name="head">How many characters to keep from the start.</param>
    /// <param name="tail">How many characters to keep from the end.</param>
    /// <param name="marker">Text placed between the kept start and end.</param>
    /// <returns>The text unchanged when it is no longer than head plus tail, otherwise the shortened text.</returns>
    internal static string HeadTail(string text, int head, int tail, string marker)
    {
        if (text.Length <= head + tail)
        {
            return text;
        }

        return text[..head] + marker + text[^tail..];
    }
}
