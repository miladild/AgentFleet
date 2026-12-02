using System.Text.Json;

namespace AgentFleet.Tests;

/// <summary>
/// Parses JSON text for the tests that need a root element to inspect.
/// </summary>
internal static class TestJson
{
    /// <summary>
    /// Parses the text and returns its root element as a copy that stays readable after the parsed document is gone.
    /// </summary>
    public static JsonElement Element(string json) => JsonDocument.Parse(json).RootElement.Clone();
}
