namespace AgentFleet;

/// <summary>
/// Records each finished fit run and decides whether it warrants a notice. A run is compared only with an earlier
/// run that measured the same sizes, since a run stopped early would hide a regression.
/// </summary>
internal sealed partial class WeeklyFitProbeService
{
    private void OnFitFinished(FitProbeJobSnapshot job)
    {
        try
        {
            lock (_gate)
            {
                if (!_weeklyJobs.Remove(job.Id))
                {
                    return;
                }

                // The notice is started under the gate, so a status read never shows a regression ahead of its notice.
                // The webhook call itself runs in the background.
                WeeklyFitNotice? notice = Record(job);
                SaveState();
                if (notice is not null)
                {
                    _ = SendNoticeAsync(notice);
                }
            }
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "The weekly fit measurement of {Node} could not be compared with the one before.", job.Node);
        }
    }

    // Compares a finished weekly run with the previous measurement of the same machine and model. A notice is returned only
    // when the regression is new; one that is still open from an earlier week is not sent again. Call under the gate.
    private WeeklyFitNotice? Record(FitProbeJobSnapshot job)
    {
        // A run that was stopped or cut short is not a measurement of the machine's fit, so it neither counts as a run nor compares.
        if (job.State != "complete")
        {
            return null;
        }

        DateTimeOffset finishedUtc = job.FinishedAtUtc ?? _time.GetUtcNow();
        _state.LastRunUtc = finishedUtc;

        // The history is kept in the order it was written, so a run's entries are together and the latest run comes last.
        // Only a run that measured the same sizes is a fair baseline: one stopped early says less, and would hide a regression.
        FitProbeHistoryEntry[] history = _fitProbes.HistoryFor(job.Node, job.Model);
        int[] sizes = history.Where(entry => entry.JobId == job.Id).Select(entry => entry.Context).Order().ToArray();
        string? previousJob = history
            .Where(entry => entry.JobId != job.Id)
            .GroupBy(entry => entry.JobId)
            .LastOrDefault(run => run.Select(entry => entry.Context).Order().SequenceEqual(sizes))?.Key;
        if (previousJob is null)
        {
            return null;
        }

        FitPoint[] previous = history.Where(entry => entry.JobId == previousJob).Select(FitProbeService.ToPoint).ToArray();
        FitPoint[] current = history.Where(entry => entry.JobId == job.Id).Select(FitProbeService.ToPoint).ToArray();
        return NoticeFor(job, finishedUtc, previous, current);
    }

    // Whether two runs of one machine show a regression that is new. One still open from an earlier week is not sent again. Call under the gate.
    private WeeklyFitNotice? NoticeFor(FitProbeJobSnapshot job, DateTimeOffset finishedUtc, FitPoint[] previous, FitPoint[] current)
    {
        if (!WeeklyFitRegressions.CanCompare(previous) || !WeeklyFitRegressions.CanCompare(current))
        {
            return null;
        }

        IReadOnlyList<string> reasons = WeeklyFitRegressions.Find(previous, current, _fitProbes.Thresholds());
        if (reasons.Count == 0)
        {
            _state.Regressions.Remove(job.Node);
            return null;
        }

        string summary = string.Join("; ", reasons);
        bool isNew = !_state.Regressions.TryGetValue(job.Node, out WeeklyFitRegression? open) || open.Model != job.Model;
        DateTimeOffset since = isNew ? finishedUtc : open!.Since;
        _state.Regressions[job.Node] = new WeeklyFitRegression(job.Model, since, summary);
        return isNew ? new WeeklyFitNotice(job.Node, job.Model, summary, since) : null;
    }

    private async Task SendNoticeAsync(WeeklyFitNotice notice)
    {
        if (_sender is null)
        {
            _logger.LogInformation(
                "A weekly fit regression on {Node} is shown in the setup check only: no notice address is set.", notice.Node);
            return;
        }

        try
        {
            await _sender.SendAsync(notice);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "The weekly fit notice for {Node} could not be sent.", notice.Node);
        }
    }
}
