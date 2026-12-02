using System.Text.Json;
using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>
/// Adds the closest region of the file to an edit reply after repeated misses, because a model that keeps
/// retyping the same edit with small changes needs to see more of the file.
/// </summary>
internal static partial class ToolLoopGuard
{
    /// <summary>The miss in a row from which an edit reply carries the closest region of the file again.</summary>
    public const int EditMissRegionAt = 3;
    private const string EditToolName = "edit_file";
    private const string EditNotFoundStart = "Error: oldText was not found in ";

    /// <summary>
    /// The third failed edit in a row on one file, in this turn, gets the closest region of the file again, up to forty lines: a
    /// model that keeps retyping oldText with small changes is shown more of the file each time it misses. Only a not-found
    /// reply gets it; a successful edit of the file starts the count again.
    /// </summary>
    private static object? WithEditMissRegion(FunctionInvocationContext context, object? result)
    {
        if (result?.ToString() is not { } text || context.CallContent is not { } call || call.Name != EditToolName)
        {
            return result;
        }

        if (!text.StartsWith(EditNotFoundStart, StringComparison.Ordinal) || ArgumentText(call, "path") is not { } path)
        {
            return result;
        }

        int misses = ConsecutiveEditErrors(context.Messages, path) + 1;
        if (misses < EditMissRegionAt || EditMatching.LastMissRegion(path) is not { } region)
        {
            return result;
        }

        int last = region.FirstLine + region.Lines.Count - 1;
        return text + $"\n\n{Marker} {misses} edits to this file in a row failed. The closest text, lines {region.FirstLine}-{last}:\n" +
               string.Join("\n", region.Lines) + "\nCopy the exact lines from here, or read_file the region.";
    }

    // Failed edit_file calls on this path since the last successful one, counted over the calls already answered in this turn.
    private static int ConsecutiveEditErrors(IEnumerable<ChatMessage> messages, string path)
    {
        int misses = 0;
        foreach ((FunctionCallContent call, string? answer) in AnsweredCalls(messages))
        {
            if (answer is null || call.Name != EditToolName || ArgumentText(call, "path") != path)
            {
                continue;
            }

            misses = IsError(answer) ? misses + 1 : 0;
        }

        return misses;
    }

    private static string? ArgumentText(FunctionCallContent call, string name)
    {
        if (call.Arguments is null || !call.Arguments.TryGetValue(name, out object? value))
        {
            return null;
        }

        return value is JsonElement element
            ? element.ValueKind == JsonValueKind.String ? element.GetString() : element.ToString()
            : value?.ToString();
    }
}
