namespace AgentFleet.Tests;

public sealed class DiagramSanitizerTests
{
    [Fact]
    public void Parentheses_in_flowchart_labels_get_quoted_which_is_what_the_standard_worker_got_wrong()
    {
        string fixedCode = DiagramSanitizer.Fix("flowchart TD\n  D --> E[Heavy Hub (Ollama)]\n  E --> F[Plain]");

        Assert.Contains("E[\"Heavy Hub (Ollama)\"]", fixedCode);
        Assert.Contains("F[Plain]", fixedCode);
    }

    [Fact]
    public void Already_quoted_labels_and_other_diagram_types_are_left_alone()
    {
        const string quoted = "flowchart TD\n  A[\"Start (now)\"] --> B";
        const string sequence = "sequenceDiagram\n  A->>B: call (x)";

        Assert.Equal(quoted, DiagramSanitizer.Fix(quoted));
        Assert.Equal(sequence, DiagramSanitizer.Fix(sequence));
    }

    [Fact]
    public void A_code_fence_around_the_diagram_is_removed()
    {
        Assert.Equal("flowchart TD\n  A --> B", DiagramSanitizer.Fix("```mermaid\nflowchart TD\n  A --> B\n```"));
        Assert.Equal("sequenceDiagram\n  A->>B: hi", DiagramSanitizer.Fix("```\nsequenceDiagram\n  A->>B: hi\n```"));
    }
}
