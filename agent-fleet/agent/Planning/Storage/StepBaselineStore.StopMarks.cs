using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace AgentFleet;

/// <summary>The stop mark a step leaves when it stops: saved with the project's fingerprint, then read once and deleted.</summary>
internal sealed partial class StepBaselineStore
{
    /// <summary>
    /// Records that a step stopped, with the project's fingerprint at that moment (null when it could not be computed).
    /// </summary>
    internal bool SaveStopMark(string planId, int stepId, string? projectFingerprint)
    {
        if (!ValidIds(planId, stepId))
        {
            return false;
        }

        string folder = StepFolder(planId, stepId);
        string path = Path.Combine(folder, StopMarkFile);
        try
        {
            lock (_lock)
            {
                if (LinkedPaths.HasLinkedPathComponent(_directory, path))
                {
                    return false;
                }

                Directory.CreateDirectory(folder);
                StepBaselineFiles.WriteAtomically(path, JsonSerializer.SerializeToUtf8Bytes(
                    new StoredStopMark(CurrentVersion, DateTimeOffset.UtcNow, projectFingerprint), Options));
                return true;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _logger.LogWarning(exception, "A step stop mark could not be saved for plan {PlanId} step {StepId}.", planId, stepId);
            return false;
        }
    }

    /// <summary>
    /// Reads and deletes a step's stop mark. Returns null when there is none, the stored fingerprint when there is one, and the empty
    /// string when the mark is damaged, names no fingerprint, or cannot be deleted. The empty string never equals a fingerprint, so
    /// the caller treats the project as changed.
    /// </summary>
    internal string? TakeStopMark(string planId, int stepId)
    {
        if (!ValidIds(planId, stepId))
        {
            return null;
        }

        string path = Path.Combine(StepFolder(planId, stepId), StopMarkFile);
        lock (_lock)
        {
            if (!File.Exists(path))
            {
                return null;
            }

            string value = ReadStopMarkValue(path);
            try
            {
                File.Delete(path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(exception, "A step stop mark could not be deleted for plan {PlanId} step {StepId}.", planId, stepId);
                return string.Empty;
            }

            return value;
        }
    }

    // The fingerprint stored in a stop mark, or the empty string when the mark is refused, damaged or names none.
    private string ReadStopMarkValue(string path)
    {
        string value = string.Empty;
        try
        {
            if (!LinkedPaths.HasLinkedPathComponent(_directory, path))
            {
                StoredStopMark? mark = JsonSerializer.Deserialize<StoredStopMark>(File.ReadAllText(path), Options);
                if (mark is { Version: CurrentVersion, ProjectFingerprint: { } fingerprint })
                {
                    value = fingerprint;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or ArgumentException
                                              or NotSupportedException)
        {
            value = string.Empty;
        }

        return value;
    }
}
