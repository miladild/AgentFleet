namespace AgentFleet;

/// <summary>
/// What this computer has for the lab, as the API answers it. A figure that could not be read is null, never 0. The card and the
/// memory are the sizes they are sold as (16 for a 16 GB card); the free disk is in GB of 10^9 bytes.
/// </summary>
internal sealed record ModelLabHardwareView(string? CardName, double? CardGb, double? RamGb, double? FreeDiskGb);

/// <summary>
/// Reads the graphics card, the memory and the free disk space for the lab's estimates. The parts are read apart from each other,
/// so one that fails leaves the others in the answer.
/// </summary>
/// <param name="probe">Reads the card and the memory; <see cref="HardwareProbe.ReadAsync"/>, which keeps what it found about the card.</param>
/// <param name="wsl">Reads the free space on the drives the lab writes to.</param>
/// <param name="distro">The WSL distro that holds the training engine.</param>
/// <param name="labFolder">The lab folder.</param>
internal sealed class ModelLabHardwareReader(
    Func<CancellationToken, Task<HardwareInfo>> probe,
    ILabWsl wsl,
    string distro,
    string labFolder)
{
    private const double BytesPerGb = 1e9;

    /// <summary>Reads what this computer has. It fails only when the caller cancels.</summary>
    public async Task<ModelLabHardwareView> ReadAsync(CancellationToken ct)
    {
        HardwareInfo? hardware = await TryAsync(() => probe(ct), ct);
        LabDiskSpace? disk = await TryAsync(() => wsl.DiskSpaceAsync(distro, labFolder, ct), ct);
        return new ModelLabHardwareView(
            string.IsNullOrWhiteSpace(hardware?.Gpu) ? null : hardware.Gpu,
            StatedCardGb(hardware?.VramGb),
            StatedRamGb(hardware?.RamGb),
            FreeDiskGb(disk));
    }

    // A card reports a little less or more than the size it is sold as (15.9 or 16.0 for 16 GB).
    private static double? StatedCardGb(double? gb) => gb > 0 ? Math.Max(1, Math.Round(gb.Value)) : null;

    // The system keeps a part of the memory for itself, so it reports less than is built in (63.7 or 31.2). Memory is sold in even sizes.
    private static double? StatedRamGb(double? gb) => gb > 0 ? Math.Ceiling(gb.Value / 2) * 2 : null;

    // A job writes to both drives, so the smaller one counts. With one of them unknown, the smaller one is unknown too.
    private static double? FreeDiskGb(LabDiskSpace? disk) =>
        disk is { DistroDriveFreeBytes: { } distroBytes, LabDriveFreeBytes: { } labBytes }
            ? Math.Round(Math.Min(distroBytes, labBytes) / BytesPerGb, 1)
            : null;

    private static async Task<T?> TryAsync<T>(Func<Task<T>> read, CancellationToken ct) where T : class
    {
        try
        {
            return await read();
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Whatever went wrong, the page can do without the figure; the rest of the answer must still arrive.
            return null;
        }
    }
}
