namespace AgentFleet;

/// <summary>How much disk space a training job needs. GB means 10^9 bytes. The figures are estimates that no measured run has confirmed yet.</summary>
internal static class ModelLabTrainingSpace
{
    /// <summary>The least free space a job is started with, also for a model whose size is not known: 20 GB.</summary>
    public const long MinimumBytes = 20 * Gigabyte;

    private const long Gigabyte = 1_000_000_000;

    // GB for each billion weights: the downloaded base with its caches, and the model with the learned part joined into it.
    private const double Download = 2.65;
    private const double Joined = 2.0;

    /// <summary>The free bytes a job needs: the download, the joined model and each finished file, and never less than the minimum.</summary>
    /// <param name="weightsB">The billions of weights of the base model, or null when the lab has no figures for it.</param>
    /// <param name="compression">The compression of the finished files.</param>
    /// <param name="includeBaseline">Whether the untouched copy is made as well, which is a second finished file.</param>
    public static long NeededBytes(double? weightsB, string compression, bool includeBaseline)
    {
        if (weightsB is not { } weights)
        {
            return MinimumBytes;
        }

        int files = includeBaseline ? 2 : 1;
        double gigabytes = weights * (Download + Joined + files * FileSize(compression));
        return Math.Max(MinimumBytes, (long)(gigabytes * Gigabyte));
    }

    /// <summary>Why a drive has too little room, and what to do about it; null when it has enough.</summary>
    /// <param name="freeBytes">The free bytes, or null when they could not be read.</param>
    /// <param name="which">The drive, in words that can follow "on" or "and".</param>
    /// <param name="neededBytes">The free bytes the job needs.</param>
    public static (string Text, string Fix)? ProblemOf(long? freeBytes, string which, long neededBytes)
    {
        if (freeBytes is not { } free)
        {
            return ($"The free space on {which} could not be read, so training cannot start.", "Check that the drive is there, then check again.");
        }

        return free < neededBytes
            ? ($"Training needs {Gigabytes(neededBytes)} GB free, and {which} has {free / Gigabyte} GB.", "Free some space, then check again.")
            : null;
    }

    /// <summary>A size in whole GB, rounded up.</summary>
    public static long Gigabytes(long bytes) => (bytes + Gigabyte - 1) / Gigabyte;

    // GB of a finished file for each billion weights.
    private static double FileSize(string compression) => compression switch
    {
        ModelLabCompression.Large => 1.06,
        ModelLabCompression.Medium => 0.71,
        _ => 0.61,
    };
}
