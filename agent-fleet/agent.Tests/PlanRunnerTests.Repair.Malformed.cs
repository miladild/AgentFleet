using Microsoft.Extensions.AI;

namespace AgentFleet.Tests;

/// <summary>
/// A reply that wrote a tool call out as text instead of making it: the model is asked once more in the same round, the first reply
/// does not count as a round of its own, and a second such reply is treated as any reply without a call. The note that stands in
/// for shortened history has no call syntax to imitate, and a round that only left files the runner removes is not progress.
/// </summary>
public sealed partial class PlanRunnerTestsRepair : PlanRunnerTestBase
{
    private const string WrittenOutText = "edit_file({\"path\":\"a.cs\",\"oldText\":\"x\",\"newText\":\"y\"})";

    [Fact]
    public async Task A_call_written_out_as_text_is_asked_again_once_and_the_second_reply_is_used()
    {
        PlanRecord plan = RepairPlan(machine: null, PlanRecoveryScope.WorkerOnly);
        int calls = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            if (++calls == 2)
            {
                File.WriteAllText(SourceFile, "fixed");
            }

            return Task.FromResult(calls == 1 ? WrittenOutText : "Fixed it.");
        })
        {
            ToolsOf = call => call.Message == 0 ? (0, false) : (1, true)
        };

        await RepairRunner(agent, _ => File.Exists(SourceFile) && File.ReadAllText(SourceFile).Contains("fixed", StringComparison.Ordinal)
            ? Pass("check")
            : FailWith("widget::renders")).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        FakeStepSession session = Assert.Single(agent.Sessions);
        Assert.Equal(2, session.Messages.Count);
        Assert.Equal(WrittenOutCall.Reask, session.Messages[1].Text);
        Assert.Single(after.Events!, runEvent => runEvent.Kind == ModelAttemptRunner.WrittenOutCallEvent);
        PlanRunEvent round = Assert.Single(after.Events!, runEvent => runEvent.Kind == RunEventKind.RoundClassified);
        Assert.Equal("Passed", round.FailureClass);
        Assert.Equal(1, round.ToolCalls);
    }

    [Fact]
    public async Task A_second_written_out_call_in_the_same_round_is_not_asked_about_again()
    {
        PlanRecord plan = RepairPlan(machine: null, PlanRecoveryScope.WorkerOnly);
        var agent = new FakeStepAgent((_, _, _) => Task.FromResult(WrittenOutText)) { ToolsOf = _ => (0, false) };

        await RepairRunner(agent, _ => FailWith("widget::renders")).RunPlanAsync(plan.Id, default);

        FakeStepSession session = agent.Sessions[0];
        Assert.Equal(WrittenOutCall.Reask, session.Messages[1].Text);
        Assert.Single(session.Messages, message => message.Text == WrittenOutCall.Reask);
        Assert.NotEqual(PlanStatus.Done, Store.Get(plan.Id)!.Status);
    }

    [Fact]
    public async Task A_reply_that_made_a_call_is_never_asked_again_even_when_its_text_looks_like_one()
    {
        PlanRecord plan = RepairPlan(machine: null, PlanRecoveryScope.WorkerOnly);
        var agent = new FakeStepAgent((_, _, _) =>
        {
            File.WriteAllText(SourceFile, "fixed");
            return Task.FromResult(WrittenOutText);
        });

        await RepairRunner(agent, _ => Pass("check")).RunPlanAsync(plan.Id, default);

        Assert.Single(Assert.Single(agent.Sessions).Messages);
        Assert.DoesNotContain(Store.Get(plan.Id)!.Events!, runEvent => runEvent.Kind == ModelAttemptRunner.WrittenOutCallEvent);
    }

    [Theory]
    [InlineData("edit_file({\"path\":\"a.ts\"})", true)]
    [InlineData("I will look.\nread_file(path=\"a.ts\")", true)]
    [InlineData("1. run_command({\"command\":\"npm test\"})", true)]
    [InlineData("Earlier in this step you already called: edit_file x3. Their details were left out to save room.", true)]
    [InlineData("The test is wrong because the edit_file tool was not used.", false)]
    [InlineData("I called edit_file earlier (see above).", false)]
    [InlineData("", false)]
    [InlineData("Changes:\n1. edit_file(src/a.ts): fixed the rounding\n2. read_file(src/b.ts): checked it", false)]
    [InlineData("1. edit_file(src/a.ts): fixed the rounding", false)]
    public void The_reply_check_tells_a_written_out_call_from_prose(string text, bool expected) =>
        Assert.Equal(expected, WrittenOutCall.Looks(text));

    [Fact]
    public void The_note_for_shortened_history_has_no_call_syntax_to_imitate()
    {
        ChatMessage[] collapsed =
        [
            new(ChatRole.Assistant, "[earlier tool call] edit_file({\"path\":\"a.ts\",\"oldText\":\"x\"}) -> Edited; read_file({\"path\":\"a.ts\"}) -> text"),
            new(ChatRole.Assistant, "[earlier tool call] edit_file({\"path\":\"b.ts\"}) -> Edited")
        ];

        ChatMessage note = Assert.Single(CollapsedToolCalls.Merge(collapsed));

        string text = note.Text;
        Assert.StartsWith(CollapsedToolCalls.EarlierCallsSummary, text, StringComparison.Ordinal);
        Assert.Contains("edit_file x2", text, StringComparison.Ordinal);
        Assert.Contains("read_file", text, StringComparison.Ordinal);
        Assert.DoesNotContain("[", text, StringComparison.Ordinal);
        Assert.DoesNotContain("(", text, StringComparison.Ordinal);
        Assert.DoesNotContain("{", text, StringComparison.Ordinal);
        Assert.DoesNotContain("->", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_second_call_after_a_written_out_call_gets_a_fresh_stall_wait()
    {
        PlanRecord plan = RepairPlan(machine: null, PlanRecoveryScope.WorkerOnly);
        int calls = 0;
        var agent = new FakeStepAgent(async (_, _, token) =>
        {
            // Each reply takes just over half the stall limit, so one call alone is never near it (a slow machine has a 900 ms margin) while the two together are longer than the limit.
            await Task.Delay(TimeSpan.FromMilliseconds(1100), token);
            if (++calls == 2)
            {
                File.WriteAllText(SourceFile, "fixed");
            }

            return calls == 1 ? WrittenOutText : "Fixed it.";
        })
        {
            ToolsOf = call => call.Message == 0 ? (0, false) : (1, true)
        };

        Func<string, string> verify = _ => File.Exists(SourceFile) && File.ReadAllText(SourceFile).Contains("fixed", StringComparison.Ordinal)
            ? Pass("check")
            : FailWith("widget::renders");
        PlanRunner runner = new PlanRunnerBuilder(Store).WithAgent(agent).WithTools(RepairTools(verify))
            .WithStallLimit(TimeSpan.FromMilliseconds(2000)).WithStallGrace(TimeSpan.FromMilliseconds(50)).WithoutDelays().Build();

        await runner.RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal("Passed", Assert.Single(after.Events!, runEvent => runEvent.Kind == RunEventKind.RoundClassified).FailureClass);
    }

    // A round whose only changes were files the runner then removed as leftovers moved nothing: with the same failure as before, a stall.
    private async Task<FailureClass> ClassOfRoundChanging(string file, bool removedAsLeftover)
    {
        PlanRecord plan = RepairPlan(machine: null, PlanRecoveryScope.WorkerOnly);
        PlanStep step = plan.Steps[0];
        string output = FailWith("widget::renders");
        FailureFingerprint signature = PlanFailure.FailureSignature(output);
        Store.AddEvent(plan.Id, RunEvents.ForStep(step.Id, 1, step.Tier, RunEventKind.RoundClassified, "Round classified: CodeProgress.")
            with { FailureClass = "CodeProgress", FailureSignature = signature.Value, FailureSignatureSize = signature.Size });
        if (removedAsLeftover)
        {
            Store.AddEvent(plan.Id, RunEvents.ForStep(step.Id, 1, step.Tier, RunEventKind.LeftoversRemoved, "A test run created files the runner removed.")
                with { ChangedFiles = [file] });
        }

        var recorder = new RoundRecorder(Store, null);
        RoundOutcome outcome = await recorder.RecordClassifiedAsync(plan, step, 1,
            new ModelAttemptResult(step.Id, "Worked on it.", null, true, ToolCalls: 3, EditToolCalled: true),
            new RoundReport(output, false, [file], new RoundPosition(1, 2, 5)));
        return outcome.Class;
    }

    [Fact]
    public async Task A_round_that_only_left_files_the_runner_removed_is_a_stall()
    {
        Assert.Equal(FailureClass.Stall, await ClassOfRoundChanging("scratch/probe.txt", removedAsLeftover: true));
    }

    [Fact]
    public async Task A_round_that_changed_a_file_the_runner_kept_is_still_code_progress()
    {
        Assert.Equal(FailureClass.CodeProgress, await ClassOfRoundChanging("scratch/probe.txt", removedAsLeftover: false));
    }
}
