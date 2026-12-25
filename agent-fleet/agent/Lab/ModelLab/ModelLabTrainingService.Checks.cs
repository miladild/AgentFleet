namespace AgentFleet;

/// <summary>
/// What must be in order before a training job starts. The page asks for these checks beforehand and the start makes the same ones, so
/// what the page shows as ready is what the start accepts.
/// </summary>
internal sealed partial class ModelLabTrainingService
{
    // One check, and the kind of failure a start answers with when it is not in order.
    private sealed record TrainingCheck(ModelLabReadyCheck View, ModelLabFailure Failure = ModelLabFailure.Conflict);

    // The checks in the order the page shows them, with the environment that the job runs in.
    private sealed record TrainingChecks(IReadOnlyList<TrainingCheck> All, ModelLabWslEnvironment Environment);

    /// <summary>
    /// Everything that stands in the way of a job, at once. Nothing is started, loaded or unloaded for it. The environment check may be up
    /// to 60 seconds old, as on the page itself; a start asks again. A request with a wrong setting is refused as it is at the start.
    /// </summary>
    /// <param name="request">The request the start would be sent with.</param>
    /// <param name="ct">Cancels the checks.</param>
    public async Task<ModelLabReadiness> ReadyAsync(ModelLabTrainingRequest request, CancellationToken ct)
    {
        TrainingChecks checks = await CheckAsync(Validate(request, _datasets), refresh: false, ct);
        ModelLabReadyCheck[] views = [.. checks.All.Select(check => check.View)];
        return new ModelLabReadiness(views.All(check => check.Ok), views);
    }

    private async Task<TrainingChecks> CheckAsync(ValidTraining valid, bool refresh, CancellationToken ct)
    {
        ModelLabWslEnvironment environment = await CheckEnvironmentAsync(ct, refresh);
        (IReadOnlyList<string>? installed, TrainingCheck ollama) = await CheckOllamaAsync(valid.StockModel, ct);
        return new TrainingChecks(
            [
                CheckEngine(environment),
                CheckName(valid, installed ?? []),
                ollama,
                await CheckCardAsync(valid, ct),
                await CheckDiskAsync(valid, ct),
                CheckPlan(),
                CheckLab(),
            ],
            environment);
    }

    // The first thing that is not in order refuses the start, in the words the page shows.
    private static void Require(TrainingChecks checks)
    {
        if (checks.All.FirstOrDefault(check => !check.View.Ok) is { } failed)
        {
            throw new ModelLabException(failed.Failure, $"{failed.View.Text} {failed.View.Fix}");
        }
    }

    private static TrainingCheck InOrder(string id, string text) => new(new ModelLabReadyCheck(id, true, text, null));

    private static TrainingCheck NotInOrder(string id, string text, string fix, ModelLabFailure failure = ModelLabFailure.Conflict) =>
        new(new ModelLabReadyCheck(id, false, text, fix), failure);

    private TrainingCheck CheckEngine(ModelLabWslEnvironment environment)
    {
        const string id = "engine";
        if (!environment.Ready || environment.Home is null)
        {
            return NotInOrder(id, environment.Problem ?? "The training environment is not ready.", environment.Fix ?? "Check it again.");
        }

        return TrainerFolder() is null
            ? NotInOrder(id, "The training script is not in this build, and the saved source folder does not hold it.",
                "Choose the Fleet source checkout.", ModelLabFailure.Invalid)
            : InOrder(id, "The training engine is set up.");
    }

    // The registration refuses a name that Ollama already has, which would only show after hours of training.
    private TrainingCheck CheckName(ValidTraining valid, IReadOnlyList<string> installed)
    {
        const string id = "name";
        string name = valid.Name;
        if (!ModelLabTrainingPaths.IsValidName(name))
        {
            return NotInOrder(id, "The name must use only lowercase letters, digits, dots, hyphens or underscores, start with a letter or digit, and be 40 characters at most.",
                "Choose another name.", ModelLabFailure.Invalid);
        }

        if (_store.List().Any(job => string.Equals(job.Name, name, StringComparison.Ordinal)))
        {
            return NotInOrder(id, $"A training job named {name} already exists.", "Choose another name, or delete that job first.");
        }

        string[] made = valid.IncludeBaseline ? [ModelNameOf(name, BaselineKind), ModelNameOf(name, TrainedKind)] : [ModelNameOf(name, TrainedKind)];
        return made.FirstOrDefault(model => installed.Any(existing => ModelLabService.SameName(existing, model))) is { } taken
            ? NotInOrder(id, $"Ollama already has a model named {taken}.", "Choose another name, or delete that model first.")
            : InOrder(id, $"The name {name} is free.");
    }

    // The finished model is put into Ollama with the chat template of the stock model. That is only needed at the very end, so an Ollama
    // that is off refuses nothing: the model is kept then. Also gives what is installed, or null when Ollama did not say.
    private async Task<(IReadOnlyList<string>? Installed, TrainingCheck Check)> CheckOllamaAsync(string stockModel, CancellationToken ct)
    {
        const string id = "ollama";
        Uri root;
        try
        {
            root = _registrar.OllamaRoot();
        }
        catch (ModelLabException exception)
        {
            return (null, NotInOrder(id, exception.Message, "Name one machine as the hub in the machine settings: the finished model is put into its Ollama."));
        }

        IReadOnlyList<string> installed;
        try
        {
            installed = await _ollama.TagsAsync(root, ct);
        }
        catch (ModelLabException)
        {
            return (null, InOrder(id, "Ollama is off or does not answer: the finished model is kept and can be added later."));
        }

        return (installed, installed.Any(model => ModelLabService.SameName(model, stockModel))
            ? InOrder(id, $"Ollama runs and has {stockModel}.")
            : NotInOrder(id, $"Ollama does not have {stockModel}, whose chat template the finished model needs.", $"Download {stockModel}, then check again."));
    }

    // A job that is too big for the card is said first: waiting does not help it. A card or a model whose size is not known is let through.
    private async Task<TrainingCheck> CheckCardAsync(ValidTraining valid, CancellationToken ct)
    {
        const string id = "card";
        if (ModelLabModelSizes.Find(valid.BaseModel) is { } size && _hardware is not null && (await _hardware(ct)).CardGb is { } cardGb &&
            ModelLabCardNeed.ProblemOf(size, valid.LoraRank, valid.BatchSize, valid.MaxSeqLength, valid.IncludeBaseline, cardGb) is { } tooBig)
        {
            return NotInOrder(id, tooBig.Text, tooBig.Fix, ModelLabFailure.Invalid);
        }

        CardOutlook outlook = await _cardGuard.LookForLabJobAsync(_localOllama, ct);
        if (!outlook.Clear)
        {
            return NotInOrder(id, outlook.Reason!, "Wait until it has finished, then check again.");
        }

        return InOrder(id, outlook.Loaded.Count == 0
            ? "Nothing the lab knows of keeps the graphics card. Its memory is read when the job starts."
            : $"The graphics card can be used: {string.Join(" and ", outlook.Loaded)} is asked to unload its model when the job starts.");
    }

    // Training writes the base, the datasets and the GGUF files to the distro's drive and the lab folder's drive. A drive with too little
    // space, or one that cannot be read, refuses the job before anything is written.
    private async Task<TrainingCheck> CheckDiskAsync(ValidTraining valid, CancellationToken ct)
    {
        const string id = "disk";
        long needed = ModelLabTrainingSpace.NeededBytes(ModelLabModelSizes.Find(valid.BaseModel)?.WeightsB, valid.Compression, valid.IncludeBaseline);
        LabDiskSpace space = await _wsl.DiskSpaceAsync(_distro, _source.LabFolder, ct);
        (string Text, string Fix)? problem = ModelLabTrainingSpace.ProblemOf(space.DistroDriveFreeBytes, "the drive that holds the WSL distro", needed)
            ?? ModelLabTrainingSpace.ProblemOf(space.LabDriveFreeBytes, "the drive that holds the lab folder", needed);
        return problem is { } found
            ? NotInOrder(id, found.Text, found.Fix, ModelLabFailure.Invalid)
            : InOrder(id, $"There is room for the {ModelLabTrainingSpace.Gigabytes(needed)} GB that the job may need.");
    }

    private TrainingCheck CheckPlan() => _planBusy()
        ? NotInOrder("plan", "A plan is running or approved.", "Training waits until it has ended.")
        : InOrder("plan", "No plan is running.");

    private TrainingCheck CheckLab() => _gate.Running() is { } busy
        ? NotInOrder("lab", $"{busy} is running.", "Wait for it to finish or stop it.")
        : InOrder("lab", "No other long job is running.");
}
