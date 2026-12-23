using System.Globalization;

namespace AgentFleet;

/// <summary>An engine found on a machine. A null version means it is there but does not say which version it is.</summary>
internal sealed record FoundEngine(string? Version);

/// <summary>What the read-only check of a machine found: its hardware, and the engines on it.</summary>
/// <param name="Os">windows, linux or macos.</param>
/// <param name="X64">True for an x86-64 processor, the only kind the pinned files are for.</param>
/// <param name="FreeBytes">Free space on the drive of the account's home folder, or null when it could not be read.</param>
/// <param name="RamGb">The machine's memory, or null when it could not be read.</param>
/// <param name="Gpu">The NVIDIA card with the most memory, or null when there is none.</param>
/// <param name="HasZstd">True when zstd is installed (Linux only; Ollama's archive needs it).</param>
/// <param name="Found">The engines found in the places their own installers use, by id.</param>
/// <param name="FleetInstalled">The engines the fleet recorded as installed by itself, by id, with their versions.</param>
internal sealed record EngineFacts(
    string Os,
    bool X64,
    long? FreeBytes,
    double? RamGb,
    EngineGpu? Gpu,
    bool HasZstd,
    IReadOnlyDictionary<string, FoundEngine> Found,
    IReadOnlyDictionary<string, string> FleetInstalled)
{
    private const double BytesPerGb = 1024d * 1024 * 1024;

    /// <summary>Reads the "name=value" lines the check script prints. A line it does not know is ignored.</summary>
    public static EngineFacts Parse(bool windows, string output)
    {
        ILookup<string, string> lines = output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split('=', 2))
            .Where(pair => pair.Length == 2)
            .ToLookup(pair => pair[0], pair => pair[1].Trim(), StringComparer.Ordinal);

        long? free = Number(lines["free"].FirstOrDefault());
        long? ram = Number(lines["ram"].FirstOrDefault());
        var found = new Dictionary<string, FoundEngine>(StringComparer.Ordinal);
        var installed = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string engine in EngineCatalogue.All)
        {
            if (lines["found." + engine].FirstOrDefault() is { } version)
            {
                found[engine] = new FoundEngine(PlainVersion(version));
            }

            if (lines["fleet." + engine].FirstOrDefault() is { } marker && marker.StartsWith(EngineScripts.InstalledMarker, StringComparison.Ordinal) &&
                PlainVersion(marker[EngineScripts.InstalledMarker.Length..]) is { } own)
            {
                installed[engine] = own;
            }
        }

        return new EngineFacts(
            windows ? "windows" : "linux",
            lines["arch"].FirstOrDefault()?.ToLowerInvariant() is "amd64" or "x86_64",
            free,
            ram is null ? null : Math.Round(ram.Value / BytesPerGb, 1),
            lines["gpu"].Select(EngineGpu.Parse).OfType<EngineGpu>().OrderByDescending(card => card.VramGb).FirstOrDefault(),
            lines["zstd"].Any(),
            found,
            installed);
    }

    private static long? Number(string? text) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long value) ? value : null;

    // Only a plain version is shown: the text comes from another machine.
    private static string? PlainVersion(string text) => OllamaVersion.TryParse(text, out _) ? text.Trim() : null;
}

/// <summary>Whether an engine fits a machine: one of the words below, and the reason when it is not a plain yes.</summary>
internal sealed record EngineFit(string Word, string? Reason = null)
{
    /// <summary>The engine can be installed and should run well.</summary>
    public const string Fits = "fits";

    /// <summary>The engine can be installed, but the machine is weak for it.</summary>
    public const string Warning = "warning";

    /// <summary>The fleet cannot install the engine on this machine.</summary>
    public const string Blocked = "blocked";

    /// <summary>The machine could not be checked.</summary>
    public const string Unknown = "unknown";

    // The archives and what they unpack to are on the disk together for a while: measured on the releases, just under three times the download.
    private const int DiskFactor = 4;
    private const double SmallCardGb = 6;
    private const double SmallMemoryGb = 16;
    private const double BytesPerGb = 1024d * 1024 * 1024;

    /// <summary>
    /// Checks one engine against what is known about a machine. The disk space does not count for an engine that is already there.
    /// </summary>
    public static EngineFit Check(string engine, EngineFacts? facts, bool installed = false)
    {
        if (engine == NodeApi.Junie)
        {
            return new EngineFit(Unknown, "Junie Local is only detected. Install it with its maker's own installer.");
        }

        if (facts is null)
        {
            return new EngineFit(Unknown);
        }

        if (facts.Os is not ("windows" or "linux") || !facts.X64)
        {
            return new EngineFit(Blocked, "The fleet installs engines only on 64-bit Intel or AMD computers with Windows or Linux.");
        }

        bool windows = facts.Os == "windows";
        EnginePackage? package = EngineCatalogue.PackageFor(engine, windows, facts.Gpu);
        if (package is null)
        {
            return new EngineFit(Blocked, facts.Gpu is null
                ? "No NVIDIA card was found. The fleet installs Strata for NVIDIA cards only; for another card, use the manual steps."
                : $"The card {facts.Gpu.Name} with driver {facts.Gpu.Driver} is not supported: Strata needs driver {EngineCatalogue.Cuda12Driver(windows)} or newer and a GTX 10 series card or newer.");
        }

        if (engine == NodeApi.Ollama && !windows && !facts.HasZstd)
        {
            return new EngineFit(Blocked, "zstd is not installed on that machine (it is in the zstd package), and Ollama's archive needs it.");
        }

        long needed = package.TotalBytes * DiskFactor;
        if (!installed && facts.FreeBytes < needed)
        {
            return new EngineFit(Blocked, $"Not enough free disk space: {facts.FreeBytes / BytesPerGb:0.0} GB free, and the install needs about {needed / BytesPerGb:0} GB (models not included).");
        }

        return Weakness(facts) is { } weakness ? new EngineFit(Warning, weakness) : new EngineFit(Fits);
    }

    private static string? Weakness(EngineFacts facts)
    {
        if (facts.FreeBytes is null)
        {
            return "The free disk space could not be read.";
        }

        if (facts.Gpu is null)
        {
            return "No NVIDIA card was found, so models may run slowly on the processor.";
        }

        if (facts.Gpu.VramGb < SmallCardGb - 0.3)
        {
            return $"The graphics card has only {facts.Gpu.VramGb:0.#} GB of memory, so only small models run well.";
        }

        return facts.RamGb < SmallMemoryGb - 1 ? $"The machine has only {facts.RamGb:0.#} GB of memory, so only small models run well." : null;
    }
}
