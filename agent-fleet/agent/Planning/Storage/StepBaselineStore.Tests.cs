using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace AgentFleet;

/// <summary>The tests a step's check named before the step's changes: kept in the step's folder, so they go when its baseline goes.</summary>
internal sealed partial class StepBaselineStore
{
    private const string TestsFile = "tests-before.json";

    /// <summary>Stores the tests, unless the step has some already: the first ones are the nearest to the step's start.</summary>
    internal void SaveTests(string planId, int stepId, TestRunNames tests)
    {
        if (!ValidIds(planId, stepId))
        {
            return;
        }

        string folder = StepFolder(planId, stepId);
        string path = Path.Combine(folder, TestsFile);
        try
        {
            lock (_lock)
            {
                if (File.Exists(path) || LinkedPaths.HasLinkedPathComponent(_directory, path))
                {
                    return;
                }

                Directory.CreateDirectory(folder);
                AtomicFile.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(tests, Options));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _logger.LogWarning(exception, "The tests before the step could not be saved for plan {PlanId} step {StepId}.", planId, stepId);
        }
    }

    /// <summary>The stored tests of a step, or null when there are none or they cannot be read.</summary>
    internal TestRunNames? LoadTests(string planId, int stepId)
    {
        if (!ValidIds(planId, stepId))
        {
            return null;
        }

        string path = Path.Combine(StepFolder(planId, stepId), TestsFile);
        try
        {
            lock (_lock)
            {
                return File.Exists(path) && !LinkedPaths.HasLinkedPathComponent(_directory, path) &&
                    JsonSerializer.Deserialize<TestRunNames>(File.ReadAllText(path), Options) is { Failing: not null, Passing: not null } tests
                    ? tests
                    : null;
            }
        }
        catch (Exception exception) when (FileErrors.IsExpectedOrJson(exception))
        {
            _logger.LogWarning(exception, "The tests before the step could not be read for plan {PlanId} step {StepId}.", planId, stepId);
            return null;
        }
    }
}
