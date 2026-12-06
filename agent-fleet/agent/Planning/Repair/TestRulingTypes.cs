namespace AgentFleet;

/// <summary>The verdicts a ruling can reach.</summary>
internal enum TestRulingKind
{
    /// <summary>The ruler says the disputed test is wrong.</summary>
    TestWrong,

    /// <summary>The ruler says the code is wrong.</summary>
    CodeWrong,

    /// <summary>The ruler's answer had no usable verdict.</summary>
    NoVerdict
}

/// <summary>What an independent ruler said about a disputed frozen test.</summary>
/// <param name="Kind">Whether the test or the code is wrong, or that the ruler gave no usable verdict.</param>
/// <param name="Files">For TestWrong: the complete corrected files the ruler wrote.</param>
/// <param name="Paragraph">For CodeWrong: what the check reports and the step's own sentence that decides it.</param>
internal sealed record TestRulingVerdict(TestRulingKind Kind, IReadOnlyList<TestFileText> Files, string Paragraph)
{
    /// <summary>The verdict of a ruling that gave no usable answer.</summary>
    public static TestRulingVerdict None { get; } = new(TestRulingKind.NoVerdict, [], string.Empty);
}
