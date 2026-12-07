namespace AgentFleet;

/// <summary>
/// How file paths are compared: ignoring case on Windows, exactly elsewhere. One definition so every folder agrees.
/// </summary>
internal static class PathComparison
{
    /// <summary>Compares path strings the way the host file system does.</summary>
    public static StringComparer Comparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>The <see cref="StringComparison"/> form of <see cref="Comparer"/>.</summary>
    public static StringComparison Comparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
}
