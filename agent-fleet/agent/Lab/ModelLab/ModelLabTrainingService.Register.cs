using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// What keeps a finished run from being lost: a model that Ollama did not take stays with its job and can be added later, and the end
/// of a job is kept also when its record cannot be written.
/// </summary>
internal sealed partial class ModelLabTrainingService
{
    // How often the end of a job is written before it is only kept in memory.
    private const int SaveAttempts = 4;

    /// <summary>
    /// Adds the finished models of an ended job to Ollama that it did not take before. It runs in the background under the rules of a
    /// start: the lab does nothing else, no plan runs and the job has the graphics card. A model that cannot be added stays with the job.
    /// </summary>
    /// <param name="id">The job.</param>
    /// <param name="ct">Cancels the checks, not the adding.</param>
    public async Task<ModelLabTrainingJobView> RegisterAsync(string id, CancellationToken ct)
    {
        ModelLabTrainingJob job = Find(id);
        if (_live.ContainsKey(id) || job.RunnerMayRun)
        {
            throw new ModelLabException(ModelLabFailure.Conflict, "That training job has not ended yet.");
        }

        RequireFilesToAdd(job);
        (IReadOnlyList<string>? installed, TrainingCheck ollama) = await CheckOllamaAsync(job.StockModel, ct);
        if (installed is null || !ollama.View.Ok)
        {
            throw new ModelLabException(ModelLabFailure.Conflict, $"{ollama.View.Text} {ollama.View.Fix ?? "Start Ollama first. The lab never starts it by itself."}");
        }

        (LabJobLease lease, CardLease card) = await TakeGateAndCardAsync("a finished model is being added to Ollama on the same computer", ct);
        try
        {
            // Read again: another request may have added the models since the first look.
            job = Find(id);
            RequireFilesToAdd(job);
            var live = new LiveTraining { AddsKeptModels = true };
            _live[id] = live;
            _ = Task.Run(() => AddKeptModelsAsync(job, live, lease, card));
            return View(job);
        }
        catch
        {
            card.Dispose();
            lease.Dispose();
            throw;
        }
    }

    private void RequireFilesToAdd(ModelLabTrainingJob job)
    {
        if (job.NotAdded.Count == 0)
        {
            throw new ModelLabException(ModelLabFailure.Conflict, "That training job has no finished model that still has to be added to Ollama.");
        }

        if (!job.NotAdded.Any(file => _files.FileExists(job.Distro, file.GgufPath)))
        {
            throw new ModelLabException(ModelLabFailure.Conflict, "The finished model file is not there any more, so it cannot be added.");
        }
    }

    private async Task AddKeptModelsAsync(ModelLabTrainingJob job, LiveTraining live, LabJobLease lease, CardLease card)
    {
        ModelLabTrainingJob current = job;
        string? error = null;
        foreach (ModelLabFinishedFile file in job.NotAdded)
        {
            try
            {
                ModelLabTrainedModel added = await _registrar.RegisterAsync(
                    file.Kind, ModelNameOf(job.Name, file.Kind), ModelLabTrainingPaths.UncOf(job.Distro, file.GgufPath), job.StockModel, live.Cancellation.Token);
                current = current with
                {
                    Models = [.. current.Models, new ModelLabTrainingModel(file.Kind, added.Name, added.ToolsSupported)],
                    NotAdded = [.. current.NotAdded.Where(kept => kept != file)],
                };
            }
            catch (OperationCanceledException) when (live.StopRequested)
            {
                error = job.Error;
                break;
            }
            catch (Exception exception)
            {
                error = exception.Message;
            }
        }

        // A run that was cut off after its model was finished is a finished run once that model is in Ollama.
        bool finished = current.Models.Any(model => model.Kind == TrainedKind);
        current = current with { Status = finished ? ModelLabTrainingStatus.Done : job.Status, Error = error ?? (finished ? null : job.Error) };
        _live.TryRemove(job.Id, out _);
        card.Dispose();
        lease.Dispose();
        await SaveEndAsync(current);
    }

    // A file that is locked for a moment must not leave an ended job shown as running, which could not be deleted then either.
    private async Task SaveEndAsync(ModelLabTrainingJob ended)
    {
        for (int attempt = 1; attempt <= SaveAttempts; attempt++)
        {
            try
            {
                _store.Save(ended);
                return;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
            {
                await Task.Delay(_pollInterval);
            }
        }

        _store.Keep(ended);
    }

    // The files of a job with the one its last run had finished when the backend restarted: Ollama had not taken it yet.
    private static IReadOnlyList<ModelLabFinishedFile> FilesWithLast(ModelLabTrainingJob job, ModelLabRunPosition run, LiveTraining last) =>
        last.Stage == ReadyStage && !string.IsNullOrEmpty(last.GgufPath) &&
        !job.Models.Any(model => model.Kind == run.Kind) && !job.NotAdded.Any(file => file.Kind == run.Kind)
            ? [.. job.NotAdded, new ModelLabFinishedFile(run.Kind, last.GgufPath)]
            : job.NotAdded;
}
