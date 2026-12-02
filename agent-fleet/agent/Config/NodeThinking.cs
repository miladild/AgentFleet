
namespace AgentFleet;

/// <summary>
/// Whether a machine's model is asked to skip its thinking step. "off" (the default, and what a blank value means) asks the
/// model not to think first; "model" leaves that to the model's own behaviour.
/// </summary>
internal static class NodeThinking
{
    /// <summary>A model that thinks first is told not to.</summary>
    public const string Off = "off";

    /// <summary>The model's own behaviour.</summary>
    public const string Model = "model";

    /// <summary>The thinking setting a machine uses: the trimmed, lower-case value, or off when the value is blank.</summary>
    public static string Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? Off : value.Trim().ToLowerInvariant();
}
