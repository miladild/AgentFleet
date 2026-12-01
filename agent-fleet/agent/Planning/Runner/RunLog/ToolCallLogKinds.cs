namespace AgentFleet;

/// <summary>
/// The run-log kinds that record a worker round's tool calls, so that a restart can tell whether the round could have changed
/// anything besides the worker's files: the round's mark is followed by no changing call only if it made none. The attempt
/// writes them and the interrupted-step recovery reads them.
/// </summary>
internal static class ToolCallLogKinds
{
    /// <summary>The mark that says a worker round's tool calls are logged from here on.</summary>
    internal const string ToolLoggedEvent = "tool-logged";

    /// <summary>The run-log kind of a worker round's tool call that may have changed something.</summary>
    internal const string ChangingToolEvent = "changing-tool-called";
}
