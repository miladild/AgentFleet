using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// Loads and saves the weekly check's state file, which holds when the check last ran and the regressions found
/// per machine.
/// </summary>
internal sealed partial class WeeklyFitProbeService
{
    private WeeklyFitState LoadState()
    {
        if (JsonFile.TryRead<WeeklyFitState>(_statePath, JsonOptions, _logger, "the weekly fit measurement state; starting without it") is { } saved)
        {
            // A hand-edited file can hold nulls where the regressions belong. They are dropped, so one bad entry cannot fail every status read.
            saved.Regressions = (saved.Regressions ?? new()).Where(entry => entry.Value is not null)
                .ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
            return saved;
        }

        return new WeeklyFitState();
    }

    // Written through a temporary file, so a crash mid-write cannot leave a half-written state behind.
    private void SaveState()
    {
        try
        {
            JsonFile.Write(_statePath, _state, JsonOptions);
        }
        catch (Exception exception) when (FileErrors.IsExpected(exception))
        {
            _logger.LogWarning(exception, "Could not save the weekly fit measurement state.");
        }
    }

    private sealed class WeeklyFitState
    {
        public DateTimeOffset? LastRunUtc { get; set; }

        public Dictionary<string, WeeklyFitRegression> Regressions { get; set; } = new(StringComparer.Ordinal);
    }
}
