using System.Runtime.InteropServices;

namespace AgentFleet;

/// <summary>What this computer has: operating system, memory, graphics card, the folder Ollama keeps models in, and the free space there.</summary>
internal sealed record HardwareInfo(
    string Os,
    string OsFamily,
    double RamGb,
    string? Gpu,
    double VramGb,
    bool UnifiedMemory,
    string ModelsFolder,
    double? FreeDiskGb)
{
    /// <summary>
    /// Memory a model can sit in at full speed: the graphics card's, or the part of a Mac's shared memory macOS
    /// lets the graphics side use (about two thirds).
    /// </summary>
    public double ModelMemoryGb => VramGb > 0 ? VramGb : UnifiedMemory ? Math.Round(RamGb * 0.66, 1) : 0;
}

/// <summary>What this computer can run: memory, graphics card and disk space, read once.</summary>
internal static class HardwareProbe
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static (string? Name, double Gb)? _gpu;
    private static IReadOnlyList<GpuCard>? _nvidiaCards;

    /// <summary>Reads this computer's memory, graphics card, models folder and free disk space.</summary>
    public static async Task<HardwareInfo> ReadAsync(CancellationToken cancellationToken)
    {
        double ramGb = Math.Round(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1024d / 1024 / 1024, 1);
        (string? gpuName, double vramGb) = await GpuAsync(cancellationToken);
        bool unified = OperatingSystem.IsMacOS() && RuntimeInformation.OSArchitecture == Architecture.Arm64;
        string models = ModelsFolder();
        return new HardwareInfo(
            RuntimeInformation.OSDescription,
            OsFamily(),
            ramGb,
            unified && gpuName is null ? "Apple silicon (shared memory)" : gpuName,
            vramGb,
            unified,
            models,
            FreeDiskGb(models));
    }

    /// <summary>The operating system family the fleet uses in its messages: windows, macos or linux.</summary>
    public static string OsFamily() =>
        OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux";

    // Where Ollama keeps models on this machine, for the free-space check.
    private static string ModelsFolder()
    {
        string? configured = Environment.GetEnvironmentVariable("OLLAMA_MODELS");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured;
        }

        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string mine = Path.Combine(home, ".ollama", "models");
        // The Linux installer runs Ollama as its own service account.
        return OperatingSystem.IsLinux() && !Directory.Exists(mine) && Directory.Exists("/usr/share/ollama/.ollama/models")
            ? "/usr/share/ollama/.ollama/models"
            : mine;
    }

    private static double? FreeDiskGb(string folder)
    {
        try
        {
            string? existing = folder;
            while (existing is not null && !Directory.Exists(existing))
            {
                existing = Path.GetDirectoryName(existing);
            }

            if (existing is null)
            {
                return null;
            }

            return Math.Round(new DriveInfo(Path.GetPathRoot(Path.GetFullPath(existing))!).AvailableFreeSpace / 1024d / 1024 / 1024, 1);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static async Task<(string? Name, double Gb)> GpuAsync(CancellationToken cancellationToken)
    {
        if (_gpu is { } cached)
        {
            return cached;
        }

        await Gate.WaitAsync(cancellationToken);
        try
        {
            if (_gpu is { } again)
            {
                return again;
            }

            (string? Name, double Gb) found = await NvidiaAsync(cancellationToken) ?? WindowsAdapter() ?? (null, 0);
            _gpu = found;
            return found;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Every NVIDIA card on this computer, as nvidia-smi lists them; empty when there is none. Read once.</summary>
    public static async Task<IReadOnlyList<GpuCard>> CardsAsync(CancellationToken cancellationToken)
    {
        if (_nvidiaCards is { } cached)
        {
            return cached;
        }

        await Gate.WaitAsync(cancellationToken);
        try
        {
            return _nvidiaCards ??= await NvidiaCardsAsync(cancellationToken);
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task<(string? Name, double Gb)?> NvidiaAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<GpuCard> cards = _nvidiaCards ??= await NvidiaCardsAsync(cancellationToken);

        // One line per card; a model can use the biggest one.
        GpuCard? best = cards.OrderByDescending(card => card.VramGb).FirstOrDefault();
        return best is null ? null : (best.Name, best.VramGb);
    }

    /// <summary>The full path of nvidia-smi, the program that comes with NVIDIA's driver, or null when it is not on this computer.</summary>
    public static string? FindNvidiaSmi()
    {
        string? smi = QuickProcess.FindOnPath("nvidia-smi");
        if (smi is null && OperatingSystem.IsWindows())
        {
            string system = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "nvidia-smi.exe");
            smi = File.Exists(system) ? system : null;
        }

        return smi;
    }

    /// <summary>Whether this computer is known to have an NVIDIA card: nvidia-smi listed one, or Windows has its display driver.</summary>
    public static async Task<bool> HasNvidiaCardAsync(CancellationToken cancellationToken) =>
        (await CardsAsync(cancellationToken)).Count > 0 ||
        (await GpuAsync(cancellationToken)).Name?.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) == true;

    private static async Task<IReadOnlyList<GpuCard>> NvidiaCardsAsync(CancellationToken cancellationToken)
    {
        if (FindNvidiaSmi() is not { } smi)
        {
            return [];
        }

        QuickProcess.Result? result = await QuickProcess.RunAsync(
            smi, ["--query-gpu=name,memory.total", "--format=csv,noheader,nounits"], TimeSpan.FromSeconds(5), cancellationToken);
        return result is { ExitCode: 0 } ? MachineHardwareText.NvidiaCards(result.Output) : [];
    }

    // Other graphics cards on Windows: the display driver's registry entries hold the real memory size
    // (WMI's AdapterRAM stops at 4 GB).
    private static (string? Name, double Gb)? WindowsAdapter()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            using Microsoft.Win32.RegistryKey? display = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (display is null)
            {
                return null;
            }

            (string? Name, double Gb)? best = null;
            foreach (string name in display.GetSubKeyNames().Where(name => name.All(char.IsDigit)))
            {
                using Microsoft.Win32.RegistryKey? adapter = display.OpenSubKey(name);
                if (adapter?.GetValue("HardwareInformation.qwMemorySize") is long bytes && bytes > 0)
                {
                    double gb = Math.Round(bytes / 1024d / 1024 / 1024, 1);
                    if (best is null || gb > best.Value.Gb)
                    {
                        best = (adapter.GetValue("DriverDesc") as string, gb);
                    }
                }
            }

            return best;
        }
        catch (Exception exception) when (exception is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }
}
