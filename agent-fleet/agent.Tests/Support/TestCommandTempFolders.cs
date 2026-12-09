using System.Runtime.CompilerServices;

namespace AgentFleet.Tests;

/// <summary>
/// Gives the test run a command temp base folder of its own before any test starts. Every test that runs a plan sweeps the base
/// folder, and chat and command-tool tests make roots in it; with the real one, a test run on the hub could remove the folder of
/// a backend that runs on the same machine.
/// </summary>
internal static class TestCommandTempFolders
{
    /// <summary>The base folder the tests use: under the system temp folder, apart from the one a backend uses.</summary>
    public static string BaseFolder { get; } = Path.Combine(Path.GetTempPath(), "agentfleet-step-temp-tests");

#pragma warning disable CA2255 // A test assembly is not a library others load; the setting must be in place before the first test.
    [ModuleInitializer]
    internal static void UsePrivateBaseFolder() => CommandTempFolders.UseBaseFolder(BaseFolder);
#pragma warning restore CA2255
}
