namespace AgentFleet;

/// <summary>
/// Puts the same question to the untouched and the trained model of a finished training job, one after the other, so a person can
/// see whether the training helped. A question runs in the background and holds the lab job gate and the graphics card until both
/// models are out of memory again. Only one runs at a time. The last question of each job is kept in memory, not on disk. The
/// service never starts Ollama.
/// </summary>
internal sealed class ModelLabAskService
{
    /// <summary>The job kind the lab job gate records for a question.</summary>
    public const string JobKind = "question";

    /// <summary>The longest question, in characters.</summary>
    public const int MaxQuestionLength = 4000;

    /// <summary>How long one model may take to load and answer.</summary>
    public static readonly TimeSpan DefaultAnswerLimit = TimeSpan.FromMinutes(5);

    private readonly ModelLabTrainingStore _jobs;
    private readonly LabJobGate _gate;
    private readonly Func<bool> _planBusy;
    private readonly Func<CancellationToken, Task<CardLease>> _takeCard;
    private readonly ModelLabOllama _ollama;
    private readonly ModelLabChat _chat;
    private readonly Uri _localOllama;
    private readonly TimeSpan _answerLimit;
    private readonly TimeProvider _clock;
    private readonly object _sync = new();
    private readonly Dictionary<string, ModelLabAsk> _asks = new(StringComparer.Ordinal);

    /// <summary>Creates the service.</summary>
    /// <param name="jobs">The record of training jobs, shared with the training service.</param>
    /// <param name="gate">The lab job gate shared with the other lab jobs.</param>
    /// <param name="planBusy">True while a plan runs or is approved.</param>
    /// <param name="takeCard">Clears the graphics card for this PC's Ollama and holds it until the lease is disposed.</param>
    /// <param name="ollama">The Ollama calls that list and unload models.</param>
    /// <param name="chat">Puts the question to a model.</param>
    /// <param name="localOllama">The API root of this PC's Ollama.</param>
    /// <param name="answerLimit">How long one model may take. Tests shorten it.</param>
    /// <param name="clock">The clock the answers are timed with. Tests replace it.</param>
    public ModelLabAskService(
        ModelLabTrainingStore jobs,
        LabJobGate gate,
        Func<bool> planBusy,
        Func<CancellationToken, Task<CardLease>> takeCard,
        ModelLabOllama ollama,
        ModelLabChat chat,
        Uri localOllama,
        TimeSpan? answerLimit = null,
        TimeProvider? clock = null)
    {
        _jobs = jobs;
        _gate = gate;
        _planBusy = planBusy;
        _takeCard = takeCard;
        _ollama = ollama;
        _chat = chat;
        _localOllama = localOllama;
        _answerLimit = answerLimit ?? DefaultAnswerLimit;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>The last question put to a job's models, or null when there was none since the backend started.</summary>
    public ModelLabAsk? Read(string jobId)
    {
        _ = Find(jobId);
        lock (_sync)
        {
            return _asks.GetValueOrDefault(jobId);
        }
    }

    /// <summary>
    /// Starts a question in the background. A question that is empty or too long is refused with 400; a job without a trained
    /// model, a busy lab, a plan, and an Ollama that does not run or lacks a model are refused with 409.
    /// </summary>
    public async Task<ModelLabAsk> StartAsync(string jobId, string? question, CancellationToken ct)
    {
        string asked = Validate(question);
        AskedModels models = ModelsOf(Find(jobId));

        LabJobLease lease = _gate.TryAcquire(JobKind) ?? throw Conflict(_gate.Refusal());
        try
        {
            if (_planBusy())
            {
                throw Conflict("A plan is running or approved. Ask the question when it has ended.");
            }

            await RequireInstalledAsync(models, ct);

            var ask = new ModelLabAsk(asked, ModelLabAskStatus.Running, null, null, null);
            Publish(jobId, ask);
            _ = Task.Run(() => RunAsync(jobId, ask, models, lease), CancellationToken.None);
            return ask;
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    // Nobody waits for this task, so every failure, also an unexpected one, must end the question and free the gate.
    private async Task RunAsync(string jobId, ModelLabAsk ask, AskedModels models, LabJobLease lease)
    {
        try
        {
            // The card is given back before the end is published, so whoever reads the end finds everything free.
            using CardLease card = await _takeCard(CancellationToken.None);
            if (!card.Verdict.Clear)
            {
                throw Conflict(card.Verdict.Reason ?? "The graphics card is in use.");
            }

            if (models.Baseline is not null)
            {
                ask = ask with { Baseline = await AnswerAsync(models.Baseline, ask.Question) };
                Publish(jobId, ask);
            }

            ask = ask with { Trained = await AnswerAsync(models.Trained, ask.Question), Status = ModelLabAskStatus.Done };
        }
        catch (Exception exception)
        {
            ask = ask with { Status = ModelLabAskStatus.Failed, Error = exception.Message };
        }

        // Together, so nobody reads that the question has ended while the gate still refuses the next one.
        lock (_sync)
        {
            _asks[jobId] = ask;
            lease.Dispose();
        }
    }

    private async Task<ModelLabAnswer> AnswerAsync(string model, string question)
    {
        using var limit = new CancellationTokenSource(_answerLimit);
        long started = _clock.GetTimestamp();
        try
        {
            string text = await _chat.AnswerAsync(_localOllama, model, question, limit.Token);
            return new ModelLabAnswer(model, text, Math.Round(_clock.GetElapsedTime(started).TotalSeconds, 1));
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested)
        {
            throw new ModelLabException(ModelLabFailure.Upstream, $"{model} did not answer within {_answerLimit.TotalMinutes:0.#} minutes.");
        }
        finally
        {
            await UnloadAsync(model);
        }
    }

    // A failed unload does not hide the answer or the first failure: the request itself told Ollama not to keep the model.
    private async Task UnloadAsync(string model)
    {
        try
        {
            await _ollama.UnloadAsync(_localOllama, model, CancellationToken.None);
        }
        catch (ModelLabException)
        {
        }
    }

    // Listing the models loads none, and it starts nothing: an Ollama that does not run does not answer.
    private async Task RequireInstalledAsync(AskedModels models, CancellationToken ct)
    {
        IReadOnlyList<string> installed;
        try
        {
            installed = await _ollama.TagsAsync(_localOllama, ct);
        }
        catch (ModelLabException)
        {
            throw Conflict("Ollama is not running on this computer, and the lab does not start it. Start Ollama, then ask again.");
        }

        var names = installed.Select(WithTag).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string? model in new[] { models.Baseline, models.Trained })
        {
            if (model is not null && !names.Contains(WithTag(model)))
            {
                throw Conflict($"Ollama no longer has the model {model}.");
            }
        }
    }

    // Ollama treats "name" and "name:latest" as the same model.
    private static string WithTag(string model) => model.Contains(':', StringComparison.Ordinal) ? model : model + ":latest";

    private static string Validate(string? question)
    {
        string asked = (question ?? string.Empty).Trim();
        return asked.Length is > 0 and <= MaxQuestionLength
            ? asked
            : throw new ModelLabException(ModelLabFailure.Invalid, "The question must be 1 to 4,000 characters.");
    }

    private ModelLabTrainingJob Find(string jobId) =>
        _jobs.Find(jobId) ?? throw new ModelLabException(ModelLabFailure.NotFound, "No training job has that id.");

    private static AskedModels ModelsOf(ModelLabTrainingJob job)
    {
        string? trained = NameOf(job, ModelLabTrainingService.TrainedKind);
        return job.Status == ModelLabTrainingStatus.Done && trained is not null
            ? new AskedModels(NameOf(job, ModelLabTrainingService.BaselineKind), trained)
            : throw Conflict("Only a finished training job with a trained model can be asked.");
    }

    private static string? NameOf(ModelLabTrainingJob job, string kind) => job.Models.FirstOrDefault(model => model.Kind == kind)?.Name;

    private static ModelLabException Conflict(string message) => new(ModelLabFailure.Conflict, message);

    private void Publish(string jobId, ModelLabAsk ask)
    {
        lock (_sync)
        {
            _asks[jobId] = ask;
        }
    }

    /// <summary>The Ollama names of a job's models. The untouched one is null when the job made none.</summary>
    private sealed record AskedModels(string? Baseline, string Trained);
}
