using System.Globalization;

namespace AgentFleet;

/// <summary>One graphics card: its name and its memory in gigabytes (GiB, one decimal).</summary>
internal sealed record GpuCard(string Name, double VramGb);

/// <summary>
/// What is known about one machine's graphics cards and memory. State "known" means it was read (a machine with no
/// graphics card found has no cards and VRAM 0); "unknown" means there was no way to read it; "failed" means a read was
/// tried and did not work. Nothing is ever guessed: only a known reading carries sizes.
/// </summary>
internal sealed record MachineHardware(
    string State,
    string? Source,
    string? Os,
    IReadOnlyList<GpuCard> Gpus,
    double? RamGb,
    string? Reason,
    DateTimeOffset? CheckedAtUtc)
{
    /// <summary>The reading is known.</summary>
    public const string KnownState = "known";

    /// <summary>There is no way to read the machine.</summary>
    public const string UnknownState = "unknown";

    /// <summary>A read was tried and did not work.</summary>
    public const string FailedState = "failed";

    /// <summary>
    /// The graphics memory a model can use at full speed: every card added together, since Ollama spreads a model over all of
    /// them. Null unless the reading is known.
    /// </summary>
    public double? VramGb => State == KnownState ? Math.Round(Gpus.Sum(card => card.VramGb), 1) : null;

    /// <summary>A reading that was made. The reason is set when part of it could not be read (no graphics card found, for example).</summary>
    public static MachineHardware Known(string source, string? os, IReadOnlyList<GpuCard> gpus, double? ramGb, DateTimeOffset checkedAtUtc, string? reason = null) =>
        new(KnownState, source, os, gpus, ramGb, reason, checkedAtUtc);

    /// <summary>No reading, because there is no way to make one; the reason says why.</summary>
    public static MachineHardware Unknown(string reason) => new(UnknownState, null, null, [], null, reason, null);

    /// <summary>A read that did not work; the reason says what went wrong, in words that name no address, account or key.</summary>
    public static MachineHardware Failed(string? source, string reason, DateTimeOffset checkedAtUtc) =>
        new(FailedState, source, null, [], null, reason, checkedAtUtc);
}

/// <summary>Reads the text the hardware commands print. Anything that does not look like the expected answer reads as nothing.</summary>
internal static class MachineHardwareText
{
    private const double BytesPerGb = 1024d * 1024 * 1024;

    /// <summary>
    /// The cards in nvidia-smi's "--query-gpu=name,memory.total --format=csv,noheader,nounits" answer: one "name, MiB" line per
    /// card. The memory is the last field, so a name with a comma in it stays whole.
    /// </summary>
    public static IReadOnlyList<GpuCard> NvidiaCards(string output)
    {
        List<GpuCard> cards = [];
        foreach (string line in Lines(output))
        {
            int comma = line.LastIndexOf(',');
            if (comma <= 0)
            {
                continue;
            }

            string name = line[..comma].Trim();
            if (name.Length > 0 && double.TryParse(line[(comma + 1)..].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double mib) && mib > 0)
            {
                cards.Add(new GpuCard(name, Math.Round(mib / 1024, 1)));
            }
        }

        return cards;
    }

    /// <summary>The total memory from a "MemTotal: N kB" line of /proc/meminfo, in gigabytes; null when there is none.</summary>
    public static double? LinuxMemTotalGb(string output)
    {
        foreach (string line in Lines(output))
        {
            if (!line.StartsWith("MemTotal:", StringComparison.Ordinal))
            {
                continue;
            }

            string[] parts = line["MemTotal:".Length..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 1 && long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out long kb) && kb > 0)
            {
                return Math.Round(kb / 1024d / 1024, 1);
            }
        }

        return null;
    }

    /// <summary>A plain byte count (the first line), in gigabytes; null when the text is not a positive number.</summary>
    public static double? BytesAsGb(string output)
    {
        string? first = Lines(output).FirstOrDefault();
        return first is not null && long.TryParse(first, NumberStyles.None, CultureInfo.InvariantCulture, out long bytes) && bytes > 0
            ? Math.Round(bytes / BytesPerGb, 1)
            : null;
    }

    /// <summary>
    /// The display adapters in the CSV that PowerShell's ConvertTo-Csv prints for the display driver registry entries: a header
    /// line, then "name","bytes" per adapter. An adapter without a memory size is left out.
    /// </summary>
    public static IReadOnlyList<GpuCard> WindowsAdapters(string csv)
    {
        List<GpuCard> cards = [];
        foreach (string line in Lines(csv).Skip(1))
        {
            string[] fields = line.Split("\",\"");
            if (fields.Length != 2)
            {
                continue;
            }

            string name = fields[0].Trim('"').Trim();
            if (name.Length > 0 && long.TryParse(fields[1].Trim('"'), NumberStyles.None, CultureInfo.InvariantCulture, out long bytes) && bytes > 0)
            {
                cards.Add(new GpuCard(name, Math.Round(bytes / BytesPerGb, 1)));
            }
        }

        return cards;
    }

    private static IEnumerable<string> Lines(string output) =>
        (output ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
