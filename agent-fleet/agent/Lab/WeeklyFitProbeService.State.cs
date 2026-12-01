using System.Text.Json;

namespace AgentFleet;

internal sealed partial class WeeklyFitProbeService
{
    private WeeklyFitState LoadState()
    {
        try
        {
            if (File.Exists(_statePath) && JsonSerializer.Deserialize<WeeklyFitState>(File.ReadAllText(_statePath), JsonOptions) is { } saved)
            {
                // A hand-edited file can hold nulls where the regressions belong. They are dropped, so one bad entry cannot fail every status read.
                saved.Regressions = (saved.Regressions ?? new()).Where(entry => entry.Value is not null)
                    .ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
                return saved;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.LogWarning(exception, "Could not read the weekly fit measurement state; starting without it.");
        }

        return new WeeklyFitState();
    }

    // Written through a temporary file, so a crash mid-write cannot leave a half-written state behind.
    private void SaveState()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_statePath)!);
            string temporary = _statePath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(_state, JsonOptions));
            File.Move(temporary, _statePath, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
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
