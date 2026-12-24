namespace AgentFleet;

/// <summary>
/// Runs the project check and takes the baseline the edit gate measures against, so each later edit is judged
/// against the best state so far.
/// </summary>
internal sealed partial class EditCheckGate
{
    /// <summary>Runs the check under three times the maximum time. A check that cannot finish or throws disables the gate.</summary>
    private async Task<string?> RunCheckAsync(CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(_settings.MaximumCheckTime * 3, _time);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            return await _runCheck(limit.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Disable("the check did not finish within three times the maximum check time");
            return null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Disable($"the check threw: {exception.Message}");
            return null;
        }
    }

    private async Task TakeBaselineAsync(CancellationToken cancellationToken)
    {
        long started = _time.GetTimestamp();
        string? output = await RunCheckAsync(cancellationToken);
        TimeSpan elapsed = _time.GetElapsedTime(started);
        long milliseconds = (long)elapsed.TotalMilliseconds;
        if (output is null) return;

        _checks++;
        if (elapsed > _settings.MaximumCheckTime)
        {
            Disable("the baseline check took longer than the maximum check time");
            return;
        }

        if (!output.StartsWith("Exit code:", StringComparison.Ordinal))
        {
            Disable("the check did not run: its output does not start with the exit code");
            return;
        }

        _testsBefore ??= TestRunNames.Read(output);
        if (Score(output) is not { } score)
        {
            _feedbackOnly = true;
            _log($"baseline check: {milliseconds} ms, no failing test named, so the edits are not measured: feedback only");
            return;
        }

        _baselineLoads = score.Compiles;
        _best = new BestState(score, new Dictionary<string, byte[]?>(StringComparer.Ordinal));
        _lastScore = score;
        _lastChecked = true;
        _log($"baseline check: {milliseconds} ms, loads {Yes(score)}, {score.Failures} failing");
    }
}
