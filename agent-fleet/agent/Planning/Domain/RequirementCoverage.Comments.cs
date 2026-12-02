using System.Text;

namespace AgentFleet;

/// <summary>The comment-stripping part of the requirement coverage check: it reads test code with comments removed.</summary>
internal static partial class RequirementCoverage
{
    /// <summary>
    /// Removes the comments from source text (line breaks kept), and copies string literals whole, so a comment marker inside a
    /// string such as a URL does not hide the rest of its line. In Python a triple-quoted string (a docstring) is dropped
    /// whole: a docstring that mentions a test is not a test.
    /// </summary>
    internal static string StripComments(string text, string extension)
    {
        string lowered = extension.ToLowerInvariant();
        bool hash = lowered == ".py";
        if (!hash && !SlashCommentExtensions.Contains(lowered))
        {
            return text;
        }

        var result = new StringBuilder(text.Length);
        int index = 0;
        while (index < text.Length)
        {
            index = StripAt(result, text, index, hash);
        }

        return result.ToString();
    }

    // Appends the code at index (a comment is dropped, a literal is copied whole) and returns the index just after it.
    private static int StripAt(StringBuilder result, string text, int index, bool hash)
    {
        char current = text[index];
        if (hash && OpensTripleQuote(text, index))
        {
            int stop = TripleQuotedEnd(text, index, current);
            AppendLineBreaks(result, text, index, stop);
            return stop;
        }

        // A slash that starts a regex literal can hold a quote or a comment marker, so the literal is copied whole, as a string is.
        if (!hash && current == '/' && !(index + 1 < text.Length && text[index + 1] is '/' or '*') && StartsRegexLiteral(result))
        {
            int end = RegexLiteralEnd(text, index);
            result.Append(text, index, end - index);
            return end;
        }

        if (current is '"' or '\'' or '`')
        {
            return CopyQuoted(result, text, index, current);
        }

        if (IsLineCommentAt(text, index, hash))
        {
            return SkipLineComment(text, index);
        }

        if (!hash && IsBlockCommentAt(text, index))
        {
            int close = text.IndexOf("*/", index + 2, StringComparison.Ordinal);
            int stop = close < 0 ? text.Length : close + 2;
            AppendLineBreaks(result, text, index, stop);
            return stop;
        }

        result.Append(current);
        return index + 1;
    }

    private static bool OpensTripleQuote(string text, int index) =>
        (text[index] is '"' or '\'') && index + 2 < text.Length && text[index + 1] == text[index] && text[index + 2] == text[index];

    private static bool IsLineCommentAt(string text, int index, bool hash) =>
        hash ? text[index] == '#' : text[index] == '/' && index + 1 < text.Length && text[index + 1] == '/';

    private static bool IsBlockCommentAt(string text, int index) =>
        text[index] == '/' && index + 1 < text.Length && text[index + 1] == '*';

    // A line comment runs up to the line break, which is left for the caller to keep.
    private static int SkipLineComment(string text, int index)
    {
        while (index < text.Length && text[index] != '\n')
        {
            index++;
        }

        return index;
    }

    // Keeps the line breaks of a removed comment or docstring, so the lines after it keep their numbers.
    private static void AppendLineBreaks(StringBuilder result, string text, int start, int stop)
    {
        foreach (char skipped in text.AsSpan(start, stop - start))
        {
            if (skipped == '\n')
            {
                result.Append('\n');
            }
        }
    }

    // The index just after the Python triple-quoted string that opens at index, or the end of the text when it never closes.
    private static int TripleQuotedEnd(string text, int index, char quote)
    {
        int close = text.IndexOf(new string(quote, 3), index + 3, StringComparison.Ordinal);
        return close < 0 ? text.Length : close + 3;
    }

    // Copies a string or template literal whole, escapes included, and returns the index just after it.
    private static int CopyQuoted(StringBuilder result, string text, int index, char quote)
    {
        int end = index + 1;
        while (end < text.Length && text[end] != quote && text[end] != '\n')
        {
            end += text[end] == '\\' && quote != '`' ? 2 : 1;
        }

        end = Math.Min(end, text.Length);
        if (end < text.Length && text[end] == quote)
        {
            end++;
        }

        result.Append(text, index, end - index);
        return end;
    }

    // A slash starts a regex literal where an operand may begin: at the start, after an operator or an opening bracket, or after
    // the keyword return. After a name, a number or a closing bracket it is a division.
    private static bool StartsRegexLiteral(StringBuilder result)
    {
        int last = result.Length - 1;
        while (last >= 0 && char.IsWhiteSpace(result[last]))
        {
            last--;
        }

        if (last < 0 || "(,=:[!&|?{};+-*%<>~^".Contains(result[last]))
        {
            return true;
        }

        return last >= 5 && result.ToString(last - 5, 6) == "return";
    }

    // The end of a regex literal, flags included. A slash inside a character class does not end it, and a line break ends it too.
    private static int RegexLiteralEnd(string text, int start)
    {
        bool inClass = false;
        int index = start + 1;
        while (index < text.Length && text[index] != '\n')
        {
            char current = text[index];
            if (current == '\\')
            {
                index += 2;
                continue;
            }

            if (current == '[')
            {
                inClass = true;
            }
            else if (current == ']')
            {
                inClass = false;
            }
            else if (current == '/' && !inClass)
            {
                index++;
                while (index < text.Length && char.IsLetter(text[index]))
                {
                    index++;
                }

                return index;
            }

            index++;
        }

        return Math.Min(index, text.Length);
    }
}
