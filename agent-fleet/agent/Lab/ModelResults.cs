namespace AgentFleet;

using System.Text.Json;
using Microsoft.Extensions.Logging;

/// <summary>One model on one machine, with its own-step results for last week and this week.</summary>
internal sealed record ModelRegression(
    string? Node,
    string Model,
    int PreviousStepsDoneOnOwn,
    int PreviousStepsWorked,
    int CurrentStepsDoneOnOwn,
    int CurrentStepsWorked);

/// <summary>Finds week-on-week drops in models' own-step results and turns them into a Setup line.</summary>
internal static class ModelResults
{
    /// <summary>The models whose own-step results this week are at most half of last week's. Only models with at least five worked steps in both weeks are compared.</summary>
    public static IReadOnlyList<ModelRegression> FindRegressions(ModelScorecardsResult current, ModelScorecardsResult previous)
    {
        var previousByKey = previous.Models.ToDictionary(scorecard => (scorecard.Node, scorecard.Model));
        return current.Models
            .Where(scorecard => scorecard.StepsWorked >= 5 &&
                previousByKey.TryGetValue((scorecard.Node, scorecard.Model), out ModelScorecard? prior) &&
                prior.StepsWorked >= 5 && prior.StepsDoneOnOwn > 0 &&
                scorecard.StepsDoneOnOwn * 2 <= prior.StepsDoneOnOwn)
            .Select(scorecard =>
            {
                ModelScorecard prior = previousByKey[(scorecard.Node, scorecard.Model)];
                return new ModelRegression(scorecard.Node, scorecard.Model, prior.StepsDoneOnOwn,
                    prior.StepsWorked, scorecard.StepsDoneOnOwn, scorecard.StepsWorked);
            })
            .OrderBy(regression => regression.Node, StringComparer.Ordinal)
            .ThenBy(regression => regression.Model, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>One line of text for a regression, with the machine's name when it is known.</summary>
    public static string Describe(ModelRegression regression) =>
        $"{regression.PreviousStepsDoneOnOwn} of {regression.PreviousStepsWorked} last week, " +
        $"{regression.CurrentStepsDoneOnOwn} of {regression.CurrentStepsWorked} this week on {regression.Model}" +
        (regression.Node is null ? "." : $" ({regression.Node}).");

    /// <summary>The Setup line for model results: a fail for any regression, a warning for stale fit measurements, and ok otherwise.</summary>
    public static SetupCheck Check(
        IReadOnlyList<ModelRegression> regressions,
        IReadOnlyList<string> staleMeasurements,
        DateTimeOffset nowUtc)
    {
        string status = regressions.Count > 0 ? SetupCheckStatus.Fail
            : staleMeasurements.Count > 0 ? SetupCheckStatus.Warn
            : SetupCheckStatus.Ok;
        var details = regressions.Select(Describe).ToList();
        if (staleMeasurements.Count > 0)
        {
            details.Add("Stale fit measurements: " + string.Join(", ", staleMeasurements) + ".");
        }
        if (details.Count == 0)
        {
            details.Add($"No large drop in own-step results this week (checked {nowUtc:yyyy-MM-dd} UTC).");
        }

        return new SetupCheck("model-results", "machines", status, "Model results", string.Join(" ", details));
    }
}

/// <summary>Persists per-node weekly claims before sending, so repeated setup refreshes do not repeat a regression notice.</summary>
internal sealed class ModelRegressionNotifier
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly IModelRegressionNoticeSender _sender;
    private readonly string _statePath;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly HashSet<string> _sent = new(StringComparer.Ordinal);

    /// <summary>Loads the keys of the notices already sent, so a restart does not send them again.</summary>
    public ModelRegressionNotifier(IModelRegressionNoticeSender sender, string labDirectory, ILogger logger)
    {
        _sender = sender;
        _statePath = Path.Combine(labDirectory, "model-regression-notices.json");
        _logger = logger;
        foreach (string? key in JsonFile.TryRead<string[]>(_statePath, null, _logger, "the model-results notice history") ?? [])
        {
            if (!string.IsNullOrWhiteSpace(key)) _sent.Add(key);
        }
    }

    /// <summary>Sends one notice per machine for each week's regressions, skipping any already sent that week.</summary>
    public async Task NotifyOnceAsync(IReadOnlyList<ModelRegression> regressions, DateTimeOffset nowUtc)
    {
        DateTimeOffset weekStart = WeekStartUtc(nowUtc);
        foreach (ModelRegression regression in regressions)
        {
            string node = regression.Node ?? "not recorded";
            string key = $"{weekStart:yyyy-MM-dd}\n{node}";
            if (!await TryClaimAsync(key)) continue;

            await _sender.SendAsync(new ModelRegressionNotice(regression.Node, regression.Model,
                regression.PreviousStepsDoneOnOwn, regression.PreviousStepsWorked,
                regression.CurrentStepsDoneOnOwn, regression.CurrentStepsWorked, weekStart));
        }
    }

    /// <summary>The Monday at midnight UTC of the week that contains the given time.</summary>
    internal static DateTimeOffset WeekStartUtc(DateTimeOffset nowUtc)
    {
        DateTime utcDay = nowUtc.UtcDateTime.Date;
        int sinceMonday = ((int)utcDay.DayOfWeek + 6) % 7;
        return new DateTimeOffset(utcDay.AddDays(-sinceMonday), TimeSpan.Zero);
    }

    private async Task<bool> TryClaimAsync(string key)
    {
        await _gate.WaitAsync();
        try
        {
            if (_sent.Contains(key)) return false;

            _sent.Add(key);
            try
            {
                JsonFile.Write(_statePath, _sent.Order(StringComparer.Ordinal), JsonOptions);
                return true;
            }
            catch (Exception exception) when (FileErrors.IsExpected(exception))
            {
                _sent.Remove(key);
                _logger.LogWarning(exception, "Could not record the weekly model-results notice.");
                return false;
            }
        }
        finally
        {
            _gate.Release();
        }
    }
}
