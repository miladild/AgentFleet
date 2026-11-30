namespace AgentFleet;

internal enum TestRulingKind { TestWrong, CodeWrong, NoVerdict }

/// <summary>What an independent ruler said about a disputed frozen test.</summary>
/// <param name="Files">For TestWrong: the complete corrected files the ruler wrote.</param>
/// <param name="Paragraph">For CodeWrong: what the code must do to satisfy the test.</param>
internal sealed record TestRulingVerdict(TestRulingKind Kind, IReadOnlyList<TestFileText> Files, string Paragraph)
{
    public static TestRulingVerdict None { get; } = new(TestRulingKind.NoVerdict, [], string.Empty);
}
