using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text;
using Microsoft.Agents.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging;
using static AgentFleet.Tests.TestDoubles;

namespace AgentFleet.Tests;

// Helpers used by more than one test class of this family.
public abstract partial class PlanNoChangeTestBase
{
    internal const string BrokenOldTest = "Exit code: 1\n--- stdout ---\nFAIL test/old.test.ts\nFAILED rejects zero (3 ms)\nTests: 1 failed";

    internal const string FinalCheckCommand = "final";

    internal static PlanStepInput Listed(string title, string? verify, params string[] files) => new(title, "detail", files, verify, "standard");

    internal void SeedFiles(params string[] files)
    {
        foreach (string file in files)
        {
            WriteProjectFile(file, "old");
        }
    }

    internal static PlanStepInput StepListing(string title, params string[] files) => new(title, "detail", files, "check", "standard");

    // The tests step of test-first mode opens its conversation with the test-writer role; the fake answers that role with an audit
    // reply, so this wrapper sends every conversation to the same fake.
    internal sealed class TestWriterAgent(FakeStepAgent inner) : IStepAgent
    {
        public Task<StepAgentReply> RunStepAsync(string prompt, string tier, CancellationToken cancellationToken) =>
            inner.RunStepAsync(prompt, tier, cancellationToken);

        public IStepSession OpenSession() => inner.OpenSession();

        public IStepSession OpenSession(string? role) => inner.OpenSession();
    }

    internal const string TestsFailing = "Exit code: 1\n  Failed Limits.rejects_zero [1 ms]\nFailed! - Failed: 1, Passed: 0, Skipped: 0, Total: 1";

    internal FakeStepAgent ThreeStepAgent(string breakText, string repairText, bool lastStepEditsSource = false, params string[] middleStepAlsoWrites) => new((prompt, _, _) =>
    {
        if (prompt.Contains("project's final check", StringComparison.Ordinal))
        {
            WriteProjectFile("b.txt", repairText);
        }
        else if (prompt.Contains("This step (1 of 3)", StringComparison.Ordinal))
        {
            WriteProjectFile("a.txt", "new a");
        }
        else if (prompt.Contains("This step (2 of 3)", StringComparison.Ordinal))
        {
            WriteProjectFile("b.txt", breakText);
            foreach (string file in middleStepAlsoWrites)
            {
                WriteProjectFile(file, "middle step");
            }
        }
        else
        {
            WriteProjectFile("c.txt", "new c");
            WriteProjectFile("b.txt", "fixed");
            if (lastStepEditsSource)
            {
                WriteProjectFile("src/limits.ts", "code");
            }
        }

        return Task.FromResult("Done.");
    });

    // Step 1 edits a.txt; step 2 edits b.txt, which may break the whole project; the last step edits c.txt and b.txt.
    internal PlanRecord ThreeStepPlan(string[] lastFiles) => ThreeStepPlan(["b.txt"], lastFiles);

    // The whole-project command fails while b.txt says "broken"; every other command passes.
    internal Func<string, string> ThreeStepVerify(List<string> commands, string failure) => command =>
    {
        commands.Add(command);
        string path = Path.Combine(ProjectDirectory, "b.txt");
        if (command == FinalCheckCommand && File.Exists(path) && File.ReadAllText(path).Contains("broken", StringComparison.Ordinal))
        {
            return failure;
        }

        return Pass(command);
    };

    internal const string ToolMissing = "Exit code: 127\n--- stdout ---\n> app@0.1.0 typecheck\n> tsc --noEmit\n--- stderr ---\nsh: 1: tsc: not found";

    internal int UnlistedRounds(string planId) => Store.Get(planId)?.Events?.Count(runEvent => runEvent.Kind == UnlistedKind) ?? 0;

    internal int UntouchedRounds(string planId) => Store.Get(planId)?.Events?.Count(runEvent => runEvent.Kind == UntouchedKind) ?? 0;

    internal void WriteProjectFile(string relative, string text = "scratch") => ScratchPaths.WriteFile(ProjectDirectory, relative, text);

    // The same, with the files the middle step lists named too (to make a file that the middle and the last step both list).
    internal PlanRecord ThreeStepPlan(string[] middleFiles, string[] lastFiles) =>
        Store.Approve(Store.Create(TestPlans.Draft("Three-step plan", "goal", ProjectDirectory,
            [
                Listed("setup", "check1", "a.txt"),
                Listed("break", "check2", middleFiles),
                Listed("last", FinalCheckCommand, lastFiles)
            ])).Id)!;

    internal const string UnlistedKind = "unlisted-files";

    internal const string UntouchedKind = "untouched-files";
}
