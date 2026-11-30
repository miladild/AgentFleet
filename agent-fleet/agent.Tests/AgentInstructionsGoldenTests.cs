using System.Text.Json;

namespace AgentFleet.Tests;

public sealed class AgentInstructionsGoldenTests
{
    [Fact]
    public void Agent_instructions_match_the_golden_text()
    {
        // The golden holds the text one JSON string per line, with LF only. The built text is compared with its
        // line endings normalized to LF, because a checkout with text=auto gives CRLF on Windows and LF elsewhere.
        string actual = AgentInstructions.Build().Replace("\r\n", "\n", StringComparison.Ordinal);
        using Stream stream = typeof(AgentInstructionsGoldenTests).Assembly.GetManifestResourceStream(
            "AgentFleet.Tests.PromptGoldens.agent-instructions.json")!;
        using var reader = new StreamReader(stream);
        string[] lines = JsonSerializer.Deserialize<string[]>(reader.ReadToEnd())!;
        Assert.Equal(string.Join("\n", lines), actual);
    }
}
