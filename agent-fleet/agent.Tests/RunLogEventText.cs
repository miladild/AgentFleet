using System.Globalization;
using System.Text.RegularExpressions;

namespace AgentFleet.Tests;

/// <summary>
/// The run log as text for the characterization tests: one line per event, in order, with every field of the event. The
/// wall-clock time of an event is left out, since it differs from run to run. The temporary project folder and the run's
/// deadline are replaced by fixed words, and a measured duration is shown as present or absent only. In a model-finished
/// detail ("Model finished after N s") the seconds are replaced by the word measured on both sides before comparing, so a
/// slower or faster machine does not change the result; every other number is still compared.
/// </summary>
internal static class RunLogEventText
{
    public static void AssertEventList(string expected, IEnumerable<PlanRunEvent> events, string? projectDirectory) =>
        Assert.Equal(MeasuredSeconds(expected.ReplaceLineEndings("\n")), MeasuredSeconds(Describe(events, projectDirectory)));

    // The seconds a model run took vary from run to run, so the number in "Model finished after N s" is compared as a word.
    private static string MeasuredSeconds(string text) =>
        Regex.Replace(text, @"Model finished after \d+ s", "Model finished after <measured> s", RegexOptions.None);

    public static string Describe(IEnumerable<PlanRunEvent> events, string? projectDirectory) =>
        string.Join('\n', events.Select((runEvent, index) => string.Join(" | ",
            $"{index}",
            $"kind={Field(runEvent.Kind)}",
            $"step={Field(runEvent.StepId)}",
            $"attempt={Field(runEvent.Attempt)}",
            $"tier={Field(runEvent.Tier)}",
            $"node={Field(runEvent.Node)}",
            $"modelNode={Field(runEvent.ModelNode)}",
            $"workspaceNode={Field(runEvent.WorkspaceNode)}",
            $"rung={Field(runEvent.Rung)}",
            $"round={Field(runEvent.Round)}",
            $"changedFiles={Field(runEvent.ChangedFiles)}",
            $"detail={Stable(Field(runEvent.Detail), projectDirectory)}",
            $"failureClass={Field(runEvent.FailureClass)}",
            $"failureSignature={Field(runEvent.FailureSignature)}",
            $"failureSignatureSize={Field(runEvent.FailureSignatureSize)}",
            $"filesChanged={Field(runEvent.FilesChanged)}",
            $"toolCalls={Field(runEvent.ToolCalls)}",
            $"editToolCalled={Field(runEvent.EditToolCalled)}",
            $"durationSeconds={(runEvent.DurationSeconds is null ? "-" : "<measured>")}",
            $"checkBefore={Field(runEvent.CheckBefore)}",
            $"checkAfter={Field(runEvent.CheckAfter)}",
            $"model={Field(runEvent.Model)}",
            $"contextCeiling={Field(runEvent.ContextCeiling)}",
            $"loopGuardNotes={Field(runEvent.LoopGuardNotes)}",
            $"outcomeClass={Field(runEvent.OutcomeClass)}",
            $"seconds={(runEvent.Seconds is null ? "-" : "<measured>")}")));

    private static string Field(object? value) => value switch
    {
        null => "-",
        string text => text.Replace("\n", "\\n", StringComparison.Ordinal),
        System.Collections.IEnumerable list => "[" + string.Join(",", list.Cast<object>()) + "]",
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "-",
    };

    private static string Stable(string text, string? projectDirectory) =>
        Regex.Replace(string.IsNullOrEmpty(projectDirectory) ? text : text.Replace(projectDirectory, "<project>", StringComparison.Ordinal),
            @"\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d+)?([+-]\d{2}:\d{2}|Z)?", "<time>");
}
