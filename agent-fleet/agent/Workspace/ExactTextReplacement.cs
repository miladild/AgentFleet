namespace AgentFleet;

/// <summary>An edit_file request: the exact text to find, the text to put in its place, and whether every occurrence changes.</summary>
internal sealed record ExactTextReplacement(string OldText, string NewText, bool? ReplaceAll);
