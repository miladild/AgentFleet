namespace AgentFleet;

/// <summary>The lines a correction removed from and added to an old file, in order.</summary>
/// <param name="Removed">The lines of the old file that the correction takes out, in order.</param>
/// <param name="Added">The lines that the correction puts in, in order.</param>
/// <param name="OldLines">How many lines the old file has.</param>
/// <param name="TooLarge">True when a file has more lines than the comparison takes; then Removed and Added are empty.</param>
internal sealed record LineChange(IReadOnlyList<string> Removed, IReadOnlyList<string> Added, int OldLines, bool TooLarge);

/// <summary>
/// A plain longest-common-subsequence line diff that shows a ruling's correction and refuses one that rewrites too much
/// of a test file. Line endings are ignored. Test files are small, so the comparison is kept simple and bounded in size.
/// </summary>
internal static class LineDiff
{
    /// <summary>The longest file, in lines, that is compared; a longer one is reported as too large.</summary>
    public const int MaxLines = 4000;

    /// <summary>Compares two texts line by line and returns the lines removed from the old one and added in the new one.</summary>
    public static LineChange Compute(string oldText, string newText)
    {
        string[] a = Lines(oldText);
        string[] b = Lines(newText);
        if (a.Length > MaxLines || b.Length > MaxLines)
        {
            return new LineChange([], [], a.Length, TooLarge: true);
        }

        DifferingSpan span = DifferingSpan.Of(a, b);
        return CollectChanges(a, b, span, CommonLengths(a, b, span));
    }

    // lcs[i, j] is the longest common subsequence of the differing parts from i on.
    private static int[,] CommonLengths(string[] a, string[] b, DifferingSpan span)
    {
        int n = span.OldCount;
        int m = span.NewCount;
        var lcs = new int[n + 1, m + 1];
        for (int i = n - 1; i >= 0; i--)
        {
            for (int j = m - 1; j >= 0; j--)
            {
                lcs[i, j] = a[span.Start + i] == b[span.Start + j]
                    ? lcs[i + 1, j + 1] + 1
                    : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
            }
        }

        return lcs;
    }

    private static LineChange CollectChanges(string[] a, string[] b, DifferingSpan span, int[,] lcs)
    {
        int n = span.OldCount;
        int m = span.NewCount;
        int start = span.Start;
        var removed = new List<string>();
        var added = new List<string>();
        int x = 0;
        int y = 0;
        while (x < n && y < m)
        {
            if (a[start + x] == b[start + y])
            {
                x++;
                y++;
            }
            else if (lcs[x + 1, y] >= lcs[x, y + 1])
            {
                removed.Add(a[start + x++]);
            }
            else
            {
                added.Add(b[start + y++]);
            }
        }

        while (x < n) removed.Add(a[start + x++]);
        while (y < m) added.Add(b[start + y++]);
        return new LineChange(removed, added, a.Length, TooLarge: false);
    }

    /// <summary>The middle of two line arrays that differs: the common start and end are left out of the comparison table.</summary>
    private sealed record DifferingSpan(int Start, int OldCount, int NewCount)
    {
        public static DifferingSpan Of(string[] a, string[] b)
        {
            // The common start and end need no comparison table; only the middle that differs does.
            int start = 0;
            while (start < a.Length && start < b.Length && a[start] == b[start]) start++;
            int endA = a.Length;
            int endB = b.Length;
            while (endA > start && endB > start && a[endA - 1] == b[endB - 1])
            {
                endA--;
                endB--;
            }

            return new DifferingSpan(start, endA - start, endB - start);
        }
    }

    private static string[] Lines(string text)
    {
        string normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        if (normalized.Length == 0) return [];
        if (normalized.EndsWith('\n')) normalized = normalized[..^1];
        return normalized.Split('\n');
    }
}
