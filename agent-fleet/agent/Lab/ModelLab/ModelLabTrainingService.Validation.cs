namespace AgentFleet;

/// <summary>The checks of a training request.</summary>
internal sealed partial class ModelLabTrainingService
{
    /// <summary>A training request that passed every check, with the dataset resolved to its WSL path.</summary>
    private sealed record ValidTraining(
        string BaseModel,
        string StockModel,
        string Name,
        string DatasetId,
        string DatasetWslPath,
        int Epochs,
        int MaxSteps,
        double LearningRate,
        int MaxSeqLength,
        bool IncludeBaseline,
        int LoraRank,
        int BatchSize,
        string Compression);

    /// <summary>
    /// Checks the settings of a request. Every refusal is a bad-request failure that names the field at fault. The name is only trimmed:
    /// whether it can be used is one of the ready checks.
    /// </summary>
    private static ValidTraining Validate(ModelLabTrainingRequest request, IModelLabDatasets datasets)
    {
        string baseModel = (request.BaseModel ?? string.Empty).Trim();
        ModelLabTrainingBase? listed = ModelLabTrainingBases.Find(baseModel);
        string stockModel;
        if (listed is not null)
        {
            stockModel = listed.StockModel;
            if (!string.IsNullOrWhiteSpace(request.StockModel) && !string.Equals(request.StockModel.Trim(), listed.StockModel, StringComparison.Ordinal))
            {
                throw Invalid($"stockModel must be {listed.StockModel} for {listed.Id}.");
            }
        }
        else if (ModelLabTrainingPaths.IsCustomBaseId(baseModel))
        {
            stockModel = ModelLabService.ValidBaseName(request.StockModel);
        }
        else
        {
            throw Invalid("baseModel must be one of the listed bases or a Hugging Face id such as owner/model.");
        }

        string name = (request.Name ?? string.Empty).Trim();
        string datasetId = (request.DatasetId ?? string.Empty).Trim();
        if (datasetId.Length == 0)
        {
            throw Invalid("datasetId is required.");
        }

        string? datasetPath = datasets.PathFor(datasetId);
        if (datasetPath is null)
        {
            throw Invalid("No dataset has that id.");
        }

        if (!Path.IsPathFullyQualified(datasetPath) || !File.Exists(datasetPath))
        {
            throw Invalid("The dataset file is missing.");
        }

        int epochs = RequireInt(request.Epochs, 1, 10, "epochs must be a whole number from 1 to 10.");
        int maxSteps = RequireInt(request.MaxSteps, 0, 100000, "maxSteps must be a whole number from 0 to 100000.");
        int maxSeqLength = RequireInt(request.MaxSeqLength, ShortestSequence, LongestSequence, $"maxSeqLength must be a whole number from {ShortestSequence} to {LongestSequence}.");
        double learningRate = request.LearningRate ?? throw Invalid("learningRate is required.");
        if (!double.IsFinite(learningRate) || learningRate <= 0 || learningRate > 0.01)
        {
            throw Invalid("learningRate must be above 0 and at most 0.01.");
        }

        int loraRank = request.LoraRank ?? DefaultLoraRank;
        if (!LoraRanks.Contains(loraRank))
        {
            throw Invalid("loraRank must be 8, 16, 32 or 64.");
        }

        int batchSize = RequireInt(request.BatchSize ?? DefaultBatchSize, 1, 8, "batchSize must be a whole number from 1 to 8.");
        string compression = request.Compression ?? ModelLabCompression.Small;
        if (!ModelLabCompression.All.Contains(compression, StringComparer.Ordinal))
        {
            throw Invalid($"compression must be one of: {string.Join(", ", ModelLabCompression.All)}.");
        }

        return new ValidTraining(
            baseModel,
            stockModel,
            name,
            datasetId,
            ModelLabTrainingPaths.WslPathOf(datasetPath),
            epochs,
            maxSteps,
            learningRate,
            maxSeqLength,
            request.IncludeBaseline ?? false,
            loraRank,
            batchSize,
            compression);
    }

    private static int RequireInt(int? value, int minimum, int maximum, string message)
    {
        if (value is null || value < minimum || value > maximum) throw Invalid(message);
        return value.Value;
    }

    private static ModelLabException Invalid(string message) => new(ModelLabFailure.Invalid, message);
}
