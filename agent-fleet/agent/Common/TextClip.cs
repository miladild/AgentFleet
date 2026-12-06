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
}
