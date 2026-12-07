namespace AgentFleet;

/// <summary>A tool the model called during a turn, with its arguments as text.</summary>
internal sealed record AgentToolCall(string Name, IReadOnlyDictionary<string, string?> Arguments);

/// <summary>The model's reply to one message: its text, how many tool calls it made, whether one of them was an edit, and its loop-guard notes.</summary>
internal sealed record StepAgentReply(string Text, int ToolCalls, bool EditToolCalled, IReadOnlyList<AgentToolCall>? Calls = null, int LoopGuardNotes = 0);
