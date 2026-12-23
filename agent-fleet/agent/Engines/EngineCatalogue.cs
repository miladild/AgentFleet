using System.Globalization;

namespace AgentFleet;

/// <summary>One file of an engine's release: its exact address, its SHA-256 and its size, as the release lists them.</summary>
internal sealed record EngineFile(string Url, string Sha256, long Bytes)
{
    /// <summary>The file's plain name, the last part of its address.</summary>
    public string Name => Url[(Url.LastIndexOf('/') + 1)..];
}

/// <summary>What is installed for one engine on one kind of machine: the version and every file it needs.</summary>
internal sealed record EnginePackage(string Engine, string Version, IReadOnlyList<EngineFile> Files)
{
    /// <summary>The size of all files together.</summary>
    public long TotalBytes => Files.Sum(file => file.Bytes);
}

/// <summary>
/// The engines the fleet knows, and the exact release files it installs. Every address and SHA-256 is written here, copied from
/// the release's own list, so nothing a request, a machine or a web server says can change what is downloaded. To move to a newer
/// release, change the version, the addresses, the hashes and the sizes together.
/// </summary>
internal static class EngineCatalogue
{
    /// <summary>The engine ids in the order they are listed. They are the same words as a machine's api setting.</summary>
    public static readonly IReadOnlyList<string> All = [NodeApi.Strata, NodeApi.Magnitude, NodeApi.Ollama, NodeApi.Junie];

    /// <summary>The oldest NVIDIA driver Strata's CUDA 13 engine runs on, on both systems.</summary>
    public static readonly Version Cuda13Driver = new(580, 65);

    private const string StrataVersion = "0.2.41";
    private const string StrataRelease = "https://github.com/Niko1221/Strata/releases/download/v0.2.41/";
    private const string MagnitudeVersion = "0.3.51";
    private const string MagnitudeRelease = "https://github.com/magnitudedev/magnitude/releases/download/%40magnitudedev/cli%400.3.51/";
    private const string OllamaVersionNumber = "0.40.25";
    private const string OllamaRelease = "https://github.com/ollama/ollama/releases/download/v0.40.25/";

    // Strata is three files: the terminal program, the general engine, and the engine for the Qwen4 models.
    private static readonly EnginePackage StrataWindowsCuda13 = new(NodeApi.Strata, StrataVersion,
    [
        new(StrataRelease + "strata-control-0.1.93-windows-x86_64.zip", "837af644822d3b7ce0fd92d50ce27867bf37b4dcb275dc14329c38dbe2f618e2", 65514340),
        new(StrataRelease + "strata-engine-0.1.93-windows-x86_64-cuda-cuda13.tar.gz", "70609adf8dbb81448cfdeb48ff57824f46d87023a262f27f010dd0a6c7e16318", 548309151),
        new(StrataRelease + "strata-q4-lite-0.1.93-windows-x86_64-cuda-cuda13.tar.gz", "ddba8fc45a69f729cded64a2bd294f02a5b732833a04ef94d9f55637f43c055b", 561878176)
    ]);

    private static readonly EnginePackage StrataWindowsCuda12 = new(NodeApi.Strata, StrataVersion,
    [
        new(StrataRelease + "strata-control-0.1.93-windows-x86_64.zip", "837af644822d3b7ce0fd92d50ce27867bf37b4dcb275dc14329c38dbe2f618e2", 65514340),
        new(StrataRelease + "strata-engine-0.1.93-windows-x86_64-cuda-cuda12.tar.gz", "fff3eff649cf42811f7c9626e870c5057330fe5208f4a78d86238f1a802eef63", 870941367),
        new(StrataRelease + "strata-q4-lite-0.1.93-windows-x86_64-cuda-cuda12.tar.gz", "2f15ede52e81bc04702f1b9ad1b9cdcb1be235914339259af4269eef11ed50d2", 896321751)
    ]);

    private static readonly EnginePackage StrataLinuxCuda13 = new(NodeApi.Strata, StrataVersion,
    [
        new(StrataRelease + "strata-control-0.1.93-linux-x86_64.tar.gz", "eb37a1659b203476f105cb4e023d47969affa92e31d10fe1b9c85b37beecaf59", 97170233),
        new(StrataRelease + "strata-engine-0.1.93-linux-x86_64-cuda-cuda13.tar.gz", "2f2a9242e6253c483e08f4e93eb78cb2af4a7caa1ade82642ac75a9b829bc9a8", 627624764),
        new(StrataRelease + "strata-q4-lite-0.1.93-linux-x86_64-cuda-cuda13.tar.gz", "a4de69ba108345c4f9e94e64a57c5cdb9b3398dd35b28ceb4e01708d248e4ea2", 647668822)
    ]);

    private static readonly EnginePackage StrataLinuxCuda12 = new(NodeApi.Strata, StrataVersion,
    [
        new(StrataRelease + "strata-control-0.1.93-linux-x86_64.tar.gz", "eb37a1659b203476f105cb4e023d47969affa92e31d10fe1b9c85b37beecaf59", 97170233),
        new(StrataRelease + "strata-engine-0.1.93-linux-x86_64-cuda-cuda12.tar.gz", "de70c188affac0ca9fe46ef0e4d894af19fc945ed0ecbf43f3c61703d04f324e", 932819433),
        new(StrataRelease + "strata-q4-lite-0.1.93-linux-x86_64-cuda-cuda12.tar.gz", "dc43fb2d606740e279f982a91ab8eead3543e460cea3bdee743b4bfd5515ad53", 961919019)
    ]);

    private static readonly EnginePackage MagnitudeWindows = new(NodeApi.Magnitude, MagnitudeVersion,
        [new(MagnitudeRelease + "magnitude-cli-only-windows-x64-msvc.tar.gz", "027a226dba9c95c54d0e953c8bcf087ef2a0e19b9003ed423d82d02042e4b6fb", 170597852)]);

    private static readonly EnginePackage MagnitudeLinux = new(NodeApi.Magnitude, MagnitudeVersion,
        [new(MagnitudeRelease + "magnitude-cli-only-linux-x64-gnu.tar.gz", "f84d3936d9ac860c8e6b622ff011839d3b46aaf3402a8ec7d63c82ac50ee0651", 163642719)]);

    // The archives, not OllamaSetup.exe: the setup program starts a server and adds itself to the logon programs.
    private static readonly EnginePackage OllamaWindows = new(NodeApi.Ollama, OllamaVersionNumber,
        [new(OllamaRelease + "ollama-windows-amd64.zip", "200af8fb0c11526e1f35fff6302edd18908e571da77d30a228eeed49a73b0ec1", 1808745969)]);

    private static readonly EnginePackage OllamaLinux = new(NodeApi.Ollama, OllamaVersionNumber,
        [new(OllamaRelease + "ollama-linux-amd64.tar.zst", "48dae470e2cf4a5d42d36dcf8a9364facef4bd277bf2a7a5e7518a9991d4ef99", 1756992961)]);

    /// <summary>Every package that can be installed.</summary>
    public static readonly IReadOnlyList<EnginePackage> Packages =
    [
        StrataWindowsCuda13, StrataWindowsCuda12, StrataLinuxCuda13, StrataLinuxCuda12, MagnitudeWindows, MagnitudeLinux, OllamaWindows, OllamaLinux
    ];

    /// <summary>The oldest NVIDIA driver Strata's CUDA 12 engine runs on.</summary>
    public static Version Cuda12Driver(bool windows) => windows ? new Version(576, 2) : new Version(575, 51);

    /// <summary>
    /// The package for an engine on a machine with the given system and NVIDIA card, or null when there is none to install: Strata
    /// without a card and driver it supports, and Junie Local always.
    /// </summary>
    public static EnginePackage? PackageFor(string engine, bool windows, EngineGpu? gpu) => engine switch
    {
        NodeApi.Magnitude => windows ? MagnitudeWindows : MagnitudeLinux,
        NodeApi.Ollama => windows ? OllamaWindows : OllamaLinux,
        NodeApi.Strata when gpu is null => null,
        NodeApi.Strata when gpu.Driver >= Cuda13Driver && gpu.ComputeCapability >= new Version(7, 5) => windows ? StrataWindowsCuda13 : StrataLinuxCuda13,
        NodeApi.Strata when gpu.Driver >= Cuda12Driver(windows) && gpu.ComputeCapability >= new Version(6, 0) => windows ? StrataWindowsCuda12 : StrataLinuxCuda12,
        _ => null
    };

    /// <summary>
    /// What a person does to install the engine by hand: the same files and hashes, as commands where the system is known. A
    /// machine whose card is unknown gets the commands of the newest Strata engine and a line that says when they apply.
    /// </summary>
    public static IReadOnlyList<string> ManualSteps(string engine, string os, EngineGpu? gpu)
    {
        if (engine == NodeApi.Junie)
        {
            return ["Install Junie Local with its maker's own installer, sign in there, and choose a model in it. The fleet only detects it."];
        }

        if (os is not ("windows" or "linux"))
        {
            return [$"Open {ReleasePage(engine)} on that machine and follow the steps there for its system."];
        }

        bool windows = os == "windows";
        EnginePackage? exact = PackageFor(engine, windows, gpu);
        EnginePackage package = exact ?? (windows ? StrataWindowsCuda13 : StrataLinuxCuda13);
        List<string> steps = [];
        if (exact is null)
        {
            steps.Add($"These files are for an NVIDIA card with driver {Cuda13Driver} or newer. For another card, choose the matching engine files at {ReleasePage(engine)}.");
        }

        steps.Add(windows ? "Open PowerShell in a new, empty folder and run these commands:" : "Open a terminal in a new, empty folder and run these commands:");
        foreach (EngineFile file in package.Files)
        {
            steps.Add(windows ? $"curl.exe -fL -o {file.Name} \"{file.Url}\"" : $"curl -fL -o {file.Name} '{file.Url}'");
            steps.Add(windows
                ? $"if ((Get-FileHash {file.Name}).Hash -ne '{file.Sha256}') {{ throw 'Wrong SHA-256: do not use {file.Name}' }}"
                : $"echo '{file.Sha256}  {file.Name}' | sha256sum -c -");
        }

        steps.AddRange(UnpackSteps(package, windows));
        return steps;
    }

    private static IEnumerable<string> UnpackSteps(EnginePackage package, bool windows)
    {
        string first = package.Files[0].Name;
        switch (package.Engine)
        {
            case NodeApi.Strata:
                string strata = windows ? @".\terminal\bin\strata.cmd" : "./terminal/bin/strata";
                yield return "mkdir terminal";
                yield return windows ? $"tar.exe -xf {first} -C terminal" : $"tar -xzf {first} -C terminal";
                foreach (EngineFile engine in package.Files.Skip(1))
                {
                    yield return $"{strata} components install-file {engine.Name}";
                }

                yield return windows
                    ? "$env:STRATA_NO_AUTO_UPDATE='1'; $env:STRATA_UPDATE_CHECK='0'"
                    : "export STRATA_NO_AUTO_UPDATE=1 STRATA_UPDATE_CHECK=0";
                yield return $"{strata} launch";
                break;
            case NodeApi.Magnitude:
                yield return windows
                    ? $"$v = \"$env:USERPROFILE\\.magnitude\\cli\\{package.Version}\"; mkdir $v; tar.exe -xf {first} -C $v"
                    : $"mkdir -p ~/.magnitude/cli/{package.Version} ~/.magnitude/bin && tar -xzf {first} -C ~/.magnitude/cli/{package.Version}";
                yield return windows
                    ? $"Set-Content -Encoding ascii \"$env:USERPROFILE\\.magnitude\\cli\\current\" '{package.Version}'; mkdir \"$env:LOCALAPPDATA\\Programs\\Magnitude CLI\"; copy \"$v\\magnitude-launcher.exe\" \"$env:LOCALAPPDATA\\Programs\\Magnitude CLI\\magnitude.exe\""
                    : $"ln -s {package.Version} ~/.magnitude/cli/current && ln -s ../cli/current/magnitude ~/.magnitude/bin/magnitude";
                yield return windows ? "& \"$env:LOCALAPPDATA\\Programs\\Magnitude CLI\\magnitude.exe\" serve" : "~/.magnitude/bin/magnitude serve";
                break;
            default:
                yield return "mkdir ollama";
                yield return windows ? $"tar.exe -xf {first} -C ollama" : $"tar -I zstd -xf {first} -C ollama";
                yield return windows ? @".\ollama\ollama.exe serve" : "./ollama/bin/ollama serve";
                break;
        }
    }

    private static string ReleasePage(string engine) => engine switch
    {
        NodeApi.Strata => "https://github.com/Niko1221/Strata/releases/tag/v" + StrataVersion,
        NodeApi.Magnitude => "https://github.com/magnitudedev/magnitude/releases/tag/%40magnitudedev%2Fcli%40" + MagnitudeVersion,
        _ => "https://github.com/ollama/ollama/releases/tag/v" + OllamaVersionNumber
    };
}

/// <summary>An NVIDIA card as its own tool lists it. The compute capability says which generation of card it is.</summary>
internal sealed record EngineGpu(string Name, double VramGb, Version Driver, Version ComputeCapability)
{
    /// <summary>Reads one "name, memory in MiB, driver, compute capability" line, or returns null when it is not one.</summary>
    public static EngineGpu? Parse(string line)
    {
        string[] parts = line.Split(',', StringSplitOptions.TrimEntries);
        return parts.Length == 4 && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double memory) &&
               Version.TryParse(parts[2], out Version? driver) && Version.TryParse(parts[3], out Version? capability)
            ? new EngineGpu(parts[0], Math.Round(memory / 1024, 1), driver, capability)
            : null;
    }
}
