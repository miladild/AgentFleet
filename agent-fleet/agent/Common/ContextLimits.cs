namespace AgentFleet;

/// <summary>
/// The numbers and texts that code in several folders needs about the model's context window. They live here, below the
/// chat layer, so a tool or a health probe can use them without depending on the chat client.
/// </summary>
internal static class ContextLimits
{
    /// <summary>The smallest window a request asks for; the health probe asks for it when nothing is loaded.</summary>
    internal const int SmallestSize = 8192;

    /// <summary>The most tokens one answer may use; it is also the room kept for the answer in every request.</summary>
    internal const int MaxAnswerTokens = 4096;

    /// <summary>
    /// Characters per token used to estimate a prompt's size. Measured on fleet traffic with a Qwen tokenizer: tool calls and
    /// results, full of Windows paths and JSON, run 2.57 characters per token; code about 3.75, prose about 4.1. Estimating at
    /// 2.5 keeps the worst case in the window.
    /// </summary>
    internal const double CharactersPerToken = 2.5;

    /// <summary>What stands in for shortened tool output; no tool may write it into a file (see WorkspaceTools).</summary>
    internal const string RemovedMarker = "[the rest was removed to keep this conversation inside the model's window]";

    /// <summary>
    /// The start of the summary sentence that stands in for a run of collapsed tool calls in a shortened history. The chat layer
    /// writes it; the plan runner reads it to spot a model that echoes the note back instead of calling a tool.
    /// </summary>
    internal const string EarlierCallsSummary = "Earlier in this step you already called: ";
}
