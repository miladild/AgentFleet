using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

namespace AgentFleet;

internal static partial class ToolLoopGuard
{
    [GeneratedRegex(@"\b\d+(?:[.,]\d+)?\s*(?:ms|msec|milliseconds?|s|secs?|seconds?)\b|\b\d{4}-\d\d-\d\d[T ][\d:.]+Z?\b", RegexOptions.IgnoreCase)]
    private static partial Regex Timing();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    // The tool and its arguments, in a form that does not depend on key order or on how long a written file was.
    private static string KeyOf(FunctionCallContent call)
    {
        string arguments;
        try
        {
            arguments = JsonSerializer.Serialize(call.Arguments?.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .ToDictionary(pair => pair.Key, pair => pair.Value) ?? []);
        }
        catch (Exception exception) when (exception is NotSupportedException or JsonException)
        {
            arguments = string.Join(',', call.Arguments?.Keys ?? []);
        }

        return $"{call.Name}:{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(arguments)))}";
    }

    // The error text without the guard's own notes, timings and timestamps: "ran in 12 ms" and "ran in 14 ms" are the same failure.
    private static string Normalise(string result)
    {
        int note = result.IndexOf(Marker, StringComparison.Ordinal);
        int budget = result.IndexOf(RoundBudgetPrefix, StringComparison.Ordinal);
        int cut = note < 0 ? budget : budget < 0 ? note : Math.Min(note, budget);
        string text = cut >= 0 ? result[..cut] : result;
        text = Timing().Replace(text, "<time>");
        text = Spaces().Replace(text, " ").Trim();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }
}
