using System.Globalization;

namespace AgentFleet;

/// <summary>The graphics memory of this computer at one moment, every NVIDIA card added together, as <see cref="MachineHardware.VramGb"/> counts it.</summary>
/// <param name="UsedMiB">The memory that all programs together hold.</param>
/// <param name="TotalMiB">The memory there is.</param>
internal sealed record CardMemory(int UsedMiB, int TotalMiB)
{
    /// <summary>The memory nothing holds.</summary>
    public int FreeMiB => Math.Max(0, TotalMiB - UsedMiB);
}

/// <summary>What came of reading the graphics memory.</summary>
/// <param name="HasCard">True when this computer has an NVIDIA card.</param>
/// <param name="Memory">The figures; null when there is no such card, or when there is one and it could not be read.</param>
internal sealed record CardMemoryReading(bool HasCard, CardMemory? Memory)
{
    /// <summary>The reading on a computer without an NVIDIA card.</summary>
    public static CardMemoryReading NoCard { get; } = new(false, null);

    /// <summary>The reading when there is a card that did not say.</summary>
    public static CardMemoryReading Failed { get; } = new(true, null);
}

/// <summary>Reads the graphics memory of this computer with nvidia-smi. Nothing is kept: every read asks the card again.</summary>
internal static class CardMemoryReader
{
    private static readonly string[] Arguments = ["--query-gpu=memory.used,memory.total", "--format=csv,noheader,nounits"];
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    /// <summary>Reads the memory now. Throws only when the caller cancels.</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    public static Task<CardMemoryReading> ReadAsync(CancellationToken cancellationToken) =>
        ReadAsync(HardwareProbe.FindNvidiaSmi, (program, token) => QuickProcess.RunAsync(program, Arguments, Timeout, token),
            HardwareProbe.HasNvidiaCardAsync, cancellationToken);

    /// <summary>Reads the memory through the given program, and says what came of it.</summary>
    /// <param name="findProgram">The full path of nvidia-smi, or null when it is not on this computer.</param>
    /// <param name="run">Runs it; null when it could not be started.</param>
    /// <param name="hasCard">Whether this computer is known to have an NVIDIA card. Asked only when the program gave no figures: it can be left behind without one.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    internal static async Task<CardMemoryReading> ReadAsync(Func<string?> findProgram, Func<string, CancellationToken, Task<QuickProcess.Result?>> run,
        Func<CancellationToken, Task<bool>> hasCard, CancellationToken cancellationToken)
    {
        if (findProgram() is { } program && await run(program, cancellationToken) is { ExitCode: 0 } result && Parse(result.Output) is { } memory)
        {
            return new CardMemoryReading(true, memory);
        }

        return await hasCard(cancellationToken) ? CardMemoryReading.Failed : CardMemoryReading.NoCard;
    }

    /// <summary>The cards in nvidia-smi's answer, one "used, total" line in MiB per card, added together. Null when a line is anything else, or there is none.</summary>
    internal static CardMemory? Parse(string output)
    {
        int used = 0;
        int total = 0;
        foreach (string line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] fields = line.Split(',', StringSplitOptions.TrimEntries);
            if (fields.Length != 2 || !int.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out int cardUsed) ||
                !int.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out int cardTotal))
            {
                return null;
            }

            used += cardUsed;
            total += cardTotal;
        }

        return total > 0 ? new CardMemory(used, total) : null;
    }
}
