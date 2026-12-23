namespace AgentFleet;

/// <summary>One command of an install: what the job says it is doing, the script, and how long it may take.</summary>
internal sealed record EngineStep(string Stage, string Script, TimeSpan Limit);

/// <summary>
/// The commands that check a machine and install or remove an engine, as text. They are fixed: the only values put into them are
/// the engine ids, versions, file names and hashes of <see cref="EngineCatalogue"/>, never anything from a request, a machine or
/// the config. Each script finds the account's own folder by itself and prints one plain line when it fails.
/// What an install makes is recorded in a small file beside it, and only what that file records is ever removed.
/// </summary>
internal abstract class EngineScripts
{
    /// <summary>What the record file says while an install runs. Such a folder is unfinished and may be cleared.</summary>
    public const string InstallingMarker = "installing";

    /// <summary>What the record file starts with once an install is finished; the version follows.</summary>
    public const string InstalledMarker = "installed ";

    /// <summary>The name of the record file in an engine's folder.</summary>
    protected const string MarkerFile = "fleet-install.txt";

    /// <summary>A folder in Strata's own archive that holds a small model file. It came with the program, so it does not stop an uninstall.</summary>
    protected const string ShippedModelFolder = "experimental-speed-projection";

    /// <summary>How long a short command may take.</summary>
    public static readonly TimeSpan Short = TimeSpan.FromMinutes(2);

    /// <summary>How long hashing, unpacking or removing gigabytes may take.</summary>
    public static readonly TimeSpan Long = TimeSpan.FromMinutes(30);

    /// <summary>The scripts for a system.</summary>
    public static EngineScripts For(bool windows) => windows ? new EngineScriptsWindows() : new EngineScriptsLinux();

    /// <summary>The folder a release file is copied to, relative to the account's home folder, with forward slashes.</summary>
    public string DownloadFolder(string engine) => $"{EnginesFolder}/{engine}/download";

    /// <summary>The folder all engines installed by the fleet are in, relative to the account's home folder, with forward slashes.</summary>
    protected abstract string EnginesFolder { get; }

    /// <summary>Reads the hardware and the installed engines. Changes nothing. See <see cref="EngineFacts.Parse"/> for the answer.</summary>
    public abstract string Facts();

    /// <summary>Makes the engine's folder, and refuses when one is there that no unfinished install left.</summary>
    public abstract string Prepare(string engine);

    /// <summary>The steps from the copied files to a finished install, in order.</summary>
    public abstract IReadOnlyList<EngineStep> Install(EnginePackage package);

    /// <summary>Removes what a stopped or failed install left. A finished install is not touched.</summary>
    public abstract string ClearUnfinished(string engine);

    /// <summary>Removes the recorded install. Refuses while it runs or when model files are inside it.</summary>
    public abstract string Uninstall(string engine);
}
