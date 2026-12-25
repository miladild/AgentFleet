using System.Globalization;

namespace AgentFleet;

/// <summary>
/// How much graphics memory a training job needs, worked out as the page does for its estimate (learningParts and copyWarning in
/// estimateModel.ts; change both together). GB means 10^9 bytes, compared directly with the size the card is sold as. The figures are
/// estimates that no measured run has confirmed yet.
/// </summary>
internal static class ModelLabCardNeed
{
    // Kept free for the screen, the driver and other programs.
    private const double KeptFreeGb = 1.2;

    // Bytes for each weight: while learning, and at full size, as the untouched copy is loaded.
    private const double LearningBytes = 0.65;
    private const double FullBytes = 2;

    /// <summary>The GB on the card while the model learns: the model, the learned part, the working space and what is kept free.</summary>
    /// <param name="size">The figures of the base model.</param>
    /// <param name="loraRank">The size of the learned part.</param>
    /// <param name="batchSize">The examples learned from at once.</param>
    /// <param name="maxSeqLength">The longest example, in tokens.</param>
    public static double LearningGb(ModelLabModelSize size, int loraRank, int batchSize, int maxSeqLength)
    {
        double learned = (double)loraRank * size.LoraWidths * size.Layers * 10 / 1e9;
        double working = 1 + batchSize * (maxSeqLength / 2048.0) * 0.9 * (size.Width / 4096.0);
        return size.WeightsB * LearningBytes + learned + working + KeptFreeGb;
    }

    /// <summary>Why a job is too big for the card, and which setting to change; null when it fits.</summary>
    /// <param name="size">The figures of the base model.</param>
    /// <param name="loraRank">The size of the learned part.</param>
    /// <param name="batchSize">The examples learned from at once.</param>
    /// <param name="maxSeqLength">The longest example, in tokens.</param>
    /// <param name="includeBaseline">Whether the untouched copy is made as well.</param>
    /// <param name="cardGb">The memory of the card in GB.</param>
    public static (string Text, string Fix)? ProblemOf(ModelLabModelSize size, int loraRank, int batchSize, int maxSeqLength, bool includeBaseline, double cardGb)
    {
        double learning = LearningGb(size, loraRank, batchSize, maxSeqLength);
        if (learning > cardGb)
        {
            return (Needs("Learning with these settings needs", learning, cardGb),
                "Shorten the longest example, learn from fewer examples at once, or choose a smaller model.");
        }

        // The weights alone are counted here, so a copy as large as the card does not fit either.
        double copy = size.WeightsB * FullBytes;
        return includeBaseline && copy >= cardGb
            ? (Needs("The untouched copy is not compressed while it is made. It needs", copy, cardGb),
                "Turn off \"Keep an untouched copy\", or choose a smaller model.")
            : null;
    }

    private static string Needs(string what, double neededGb, double cardGb) =>
        string.Create(CultureInfo.InvariantCulture, $"{what} about {neededGb:0.#} GB of graphics memory, and the card has {cardGb:0.#} GB.");
}
