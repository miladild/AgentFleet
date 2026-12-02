using System.Security.Cryptography;
using System.Text;

namespace AgentFleet.Tests;

// Runner-level tests of a dispute: the model says a frozen test is wrong, an independent model rules on it, and a correction
// is applied on the record only when the guard accepts it. Setting off, no dispute and an unreachable ruler change nothing.
// Every run has a hard time limit, and every ruler is counted: a loop fails with a timeout or a count, not a hang.
public sealed partial class PlanRunnerTests
{
    private const string LimitTestFile = "tests/LimitTests.cs";
    private const string WrongTest = "public class LimitTests\n{\n    [Fact]\n    public void rejects_zero() { Assert.Equal(1, Limit.Check(0)); }\n}\n";
    private const string CorrectedTest = "public class LimitTests\n{\n    [Fact]\n    public void rejects_zero() { Assert.True(true); } // CORRECTED\n}\n";
    private const string TestWrongRuling = "VERDICT: TEST-WRONG\nFILE: tests/LimitTests.cs\n```csharp\n" + CorrectedTest + "```";
    private const string CodeWrongRuling = "VERDICT: CODE-WRONG\nThe limit must refuse zero before it counts the call.";
    private static readonly TimeSpan DisputeTimeLimit = TimeSpan.FromSeconds(60);

    private static readonly AgentToolCall DisputeCall = new("dispute_test", new Dictionary<string, string?>
    {
        ["tests"] = "rejects_zero",
        ["reason"] = "the test expects zero to be accepted, but the task says zero is refused"
    });

    private static string Sha256Upper(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    // The worker's own tool calls are not seen by the runner's conversation sessions, so the ruling and the review go to the
    // auditor side of the fake (a session opened with a role), and everything else is an ordinary step conversation.
    private sealed class RulingAgent(FakeStepAgent inner) : IStepAgent
    {
        public Task<StepAgentReply> RunStepAsync(string prompt, string tier, CancellationToken token) => inner.RunStepAsync(prompt, tier, token);
        public IStepSession OpenSession() => inner.OpenSession();
        public IStepSession OpenSession(string? role) =>
            role is PlanRunnerToolPolicy.TestRulingRole or PlanRunnerToolPolicy.TestRulingPromptOnlyRole or PlanRunnerToolPolicy.StepReviewRole ? inner.OpenSession(role) : inner.OpenSession();
    }

    // How many times the ruler may be asked, and what it answers. A call beyond the expected number is counted as a violation
    // and answered with CODE-WRONG, so a ruling loop ends at once and the test fails on its count.
    private sealed class RulingBudget(int maxCalls, Func<FakeAuditCall, StepAgentReply> answer)
    {
        public int Calls { get; private set; }

        public int Violations { get; private set; }

        public StepAgentReply Answer(FakeAuditCall call)
        {
            Calls++;
            if (Calls <= maxCalls)
            {
                return answer(call);
            }

            Violations++;
            return new StepAgentReply("VERDICT: CODE-WRONG\nThe ruler was asked more often than the test expects.", 0, false);
        }
    }

    // The tests step writes the test file first (testFile). Then the implementer writes the code each message, and the model
    // disputes the test in the messages that disputeAt names (the message index in the implementer's conversation: 0 is the first).
    // Only the first conversation disputes unless disputeFreshConversations is set, so a climb to a fresh conversation is quiet.
    private static FakeStepAgent DisputingImplementer(string project, Func<int, bool> disputeAt, RulingBudget budget, string testFile = WrongTest,
        bool disputeFreshConversations = false)
    {
        int calls = 0;
        return new FakeStepAgent((_, _, _) =>
        {
            if (calls++ == 0) WriteProjectFile(project, LimitTestFile, testFile);
            else WriteProjectFile(project, "src/limit.cs", $"version {calls}\n");
            return Task.FromResult("Done.");
        })
        {
            CallsOf = call => (call.Session == 1 || disputeFreshConversations && call.Session > 1) && disputeAt(call.Message) ? [DisputeCall] : [],
            Auditor = call => call.Role is PlanRunnerToolPolicy.TestRulingRole or PlanRunnerToolPolicy.TestRulingPromptOnlyRole
                ? budget.Answer(call)
                : new StepAgentReply("The check is sound.", 0, false)
        };
    }

    private static Func<string, string> CheckReadsTheTestFile(string project, string passMarker) => command =>
        command == "dotnet test"
            ? File.ReadAllText(Path.Combine(project, "tests", "LimitTests.cs")).Contains(passMarker, StringComparison.Ordinal) ? TestsPassOutput : TestsFailOutput
            : BuildPassOutput;

    // The reviewer's context window; a test sets it to try a machine with a small one.
    private int? ReviewerWindow { get; set; }

    // The step's worker, and a second worker of the same tier that rules on a dispute (a ruler is never the machine that wrote the code).
    private (PlanRecord Plan, FleetOptions Options, FleetHealthMonitor Health) DisputePlan(string project, params PlanStepInput[] steps)
    {
        var worker = new FleetNodeConfig("worker-a", "http://worker.example.test/v1", "m", "worker", "standard",
            Workspace: new FleetWorkerWorkspaceConfig("worker.example.test", "worker", "C:/fleet-test/worker-key.pem",
                "SHA256:synthetic-host-key", "/tmp/fleet-test/workspaces", "linux"));
        var reviewer = new FleetNodeConfig("worker-b", "http://reviewer.example.test/v1", "m", "worker", "standard", ContextLength: ReviewerWindow);
        FleetOptions options = OptionsWithNodes(worker, reviewer);
        var health = new FleetHealthMonitor(options, TestHttpClientFactory.Healthy());
        PlanRecord plan = NewPlan(steps);
        plan = Store.Update(plan.Id, current => current with { WorkingDirectory = project })!;
        for (int id = 1; id <= steps.Length; id++)
        {
            plan = Store.SelectMachine(plan.Id, id, "worker-a", out string? selectionError)!;
            Assert.Null(selectionError);
        }

        plan = Store.Approve(plan.Id, autoRetries: 0)!;
        return (plan, options, health);
    }

    // Runs one test against a new git project and removes the project afterwards, even when the test fails.
    private static async Task WithGitProjectAsync(Func<string, Task> test)
    {
        string project = NewGitProject();
        try
        {
            await test(project);
        }
        finally { ScratchPaths.DeleteTree(project); }
    }

    // A workspace manager with no recovery to do, for a test whose worker never needs one.
    private static FakeWorkerWorkspaceManager NoWorkspaceRecovery() => new(new WorkerWorkspaceRecoveryAnalysis([], [], []));

    // The usual dispute plan: a tests step first, then the implementation step that runs the tests.
    private (PlanRecord Plan, FleetOptions Options, FleetHealthMonitor Health) DisputeWithTests(string project) =>
        DisputePlan(project, TestsStep(), ImplementationStep("dotnet test"));
}
