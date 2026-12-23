namespace AgentFleet.Tests;

/// <summary>
/// The environment for one test of a node whose engine takes a key: no Junie Local key and no settings file to begin with (the
/// settings file points at nothing, so a test never reads the one on the computer it runs on), and the earlier values put back on
/// dispose. The environment is shared by every test in the process, so the test classes that set it join one xUnit collection and
/// run one after another.
/// </summary>
internal sealed class JunieEnvironment : IDisposable
{
    /// <summary>The xUnit collection of the test classes that set the key or the settings file.</summary>
    public const string Collection = "Junie environment";

    private static readonly string NoSettingsFile = Path.Combine(Path.GetTempPath(), "fleet-test-no-junie-settings", "server-config.json");

    private readonly string? _junieKey = Environment.GetEnvironmentVariable(NodeApi.JunieKeyVariable);
    private readonly string? _settingsFile = Environment.GetEnvironmentVariable(NodeApi.JunieSettingsVariable);
    private readonly string? _magnitudeKey = Environment.GetEnvironmentVariable(NodeApi.MagnitudeKeyVariable);
    private readonly string? _strataKey = Environment.GetEnvironmentVariable(NodeApi.StrataKeyVariable);

    /// <summary>Starts with no key and no settings file.</summary>
    public JunieEnvironment()
    {
        UseKey(null);
        UseSettingsFile(NoSettingsFile);
        UseMagnitudeKey(null);
        UseStrataKey(null);
    }

    /// <summary>Sets the Junie Local key setting, or clears it.</summary>
    /// <param name="key">The key, or null for none.</param>
    public void UseKey(string? key) => Environment.SetEnvironmentVariable(NodeApi.JunieKeyVariable, key);

    /// <summary>Points the Junie Local settings file at this path.</summary>
    /// <param name="path">The file's path.</param>
    public void UseSettingsFile(string path) => Environment.SetEnvironmentVariable(NodeApi.JunieSettingsVariable, path);

    /// <summary>Sets the Magnitude key setting, or clears it.</summary>
    /// <param name="key">The key, or null for none.</param>
    public void UseMagnitudeKey(string? key) => Environment.SetEnvironmentVariable(NodeApi.MagnitudeKeyVariable, key);

    /// <summary>Sets the Strata key setting, or clears it.</summary>
    /// <param name="key">The key, or null for none.</param>
    public void UseStrataKey(string? key) => Environment.SetEnvironmentVariable(NodeApi.StrataKeyVariable, key);

    /// <summary>Puts the settings back as they were.</summary>
    public void Dispose()
    {
        Environment.SetEnvironmentVariable(NodeApi.JunieKeyVariable, _junieKey);
        Environment.SetEnvironmentVariable(NodeApi.JunieSettingsVariable, _settingsFile);
        Environment.SetEnvironmentVariable(NodeApi.MagnitudeKeyVariable, _magnitudeKey);
        Environment.SetEnvironmentVariable(NodeApi.StrataKeyVariable, _strataKey);
    }
}
