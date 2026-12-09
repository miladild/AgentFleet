namespace AgentFleet;

/// <summary>
/// Two numbers and two texts that code in several folders needs about the model's context window. They live here, below the
/// chat layer, so a tool or a health probe can use them without depending on the chat client.
/// </summary>
internal static class ContextLimits
{
    /// <summary>The smallest window a request asks for; the health probe asks for it when nothing is loaded.</summary>
    internal const int SmallestSize = 8192;

    /// <summary>What stands in for shortened tool output; no tool may write it into a file (see WorkspaceTools).</summary>
    internal const string RemovedMarker = "[the rest was removed to keep this conversation inside the model's window]";

    /// <summary>
    /// The start of the summary sentence that stands in for a run of collapsed tool calls in a shortened history. The chat layer
    /// writes it; the plan runner reads it to spot a model that echoes the note back instead of calling a tool.
    /// </summary>
    internal const string EarlierCallsSummary = "Earlier in this step you already called: ";
}
