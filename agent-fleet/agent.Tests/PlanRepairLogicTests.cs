using Microsoft.Agents.AI;
using Microsoft.Extensions.Configuration;

namespace AgentFleet.Tests;

public sealed class PlanRepairLogicTests
{
    private static PlanRunEvent Round(int attempt, int rung, int? round, string failureClass = "CodeProgress", string? signature = null,
        IReadOnlyList<string>? files = null, string node = "worker-a") =>
        new(DateTimeOffset.UtcNow, 1, attempt, RunEventKind.RoundClassified, "standard", node, "Round classified.", node, null,
            failureClass, signature, signature is null ? 0 : 1, files?.Count ?? 0, 3, true, rung, round, files);

    [Theory]
    [InlineData(1, 0, false, "NextRound", 1)]
    [InlineData(1, 2, false, "NextRound", 1)]
    [InlineData(1, 3, false, "ContinueOnHub", 2)]
    [InlineData(1, 1, true, "ContinueOnHub", 2)]
    [InlineData(2, 1, false, "NextRound", 2)]
    [InlineData(2, 3, false, "FreshConversation", 3)]
    [InlineData(2, 1, true, "FreshConversation", 3)]
    [InlineData(3, 2, false, "NextRound", 3)]
    [InlineData(3, 3, false, "GiveUp", 3)]
    [InlineData(3, 1, true, "NextRound", 3)]
    [InlineData(3, 2, true, "NextRound", 3)]
    [InlineData(3, 3, true, "GiveUp", 3)]
    public void The_ladder_climbs_when_rounds_stop_paying_off(int rung, int rounds, bool noChange, string expected, int toRung)
    {
        RepairDecision decision = RepairLadder.Decide(rung, rounds, 3, new RoundNoChange(noChange, "nothing changed"), hubRungAvailable: true);

        Assert.Equal(Enum.Parse<RepairMove>(expected), decision.Move);
        Assert.Equal(toRung, decision.ToRung);
    }

    [Fact]
    public void Without_a_hub_rung_the_first_climb_is_a_fresh_conversation()
    {
        RepairDecision decision = RepairLadder.Decide(1, 1, 3, new RoundNoChange(Occurred: true, Why: "no edit"), hubRungAvailable: false);

        Assert.Equal(RepairMove.FreshConversation, decision.Move);
        Assert.Equal(RepairLadder.FreshRung, decision.ToRung);
        Assert.Equal("no edit", decision.Why);
    }

    [Fact]
    public void The_position_is_counted_from_the_rounds_whose_check_ran_since_the_last_climb()
    {
        PlanRunEvent[] events =
        [
            Round(1, 1, 1),
            Round(1, 1, null, "Infra"),
            Round(1, 1, 2),
            new PlanRunEvent(DateTimeOffset.UtcNow, 1, 1, RunEventKind.RungChanged, "standard", "hub", "climb", Rung: 2),
            Round(1, 2, 1),
            Round(1, 2, 2, "Passed")
        ];

        RepairPosition position = RepairLadder.PositionFrom(events);

        Assert.Equal(new RepairPosition(2, 1, 3), position);
        Assert.Equal(new RepairPosition(1, 0, 0), RepairLadder.PositionFrom([]));
    }

    [Fact]
    public void A_round_with_fewer_failing_names_than_any_before_it_is_not_charged_to_the_rung()
    {
        PlanRunEvent[] events =
        [
            Round(1, 1, 1, signature: "a\nb\nc\nd"), // the first round is always charged
            Round(1, 1, 2, signature: "a\nb\nc"),    // 3 < 4: progress, free
            Round(1, 1, 3, signature: "a\nb"),       // 2 < 3: progress, free
            Round(1, 1, 4, signature: "x\ny")        // 2 is not fewer than 2: charged
        ];

        Assert.Equal(new RepairPosition(1, 2, 4), RepairLadder.PositionFrom(events));
        Assert.Equal(2, RepairLadder.BestFailing(events));
    }

    [Fact]
    public void A_worse_round_and_a_round_whose_failures_cannot_be_counted_are_charged()
    {
        PlanRunEvent[] events =
        [
            Round(1, 1, 1, signature: "a\nb\nc"),
            Round(1, 1, 2, signature: "a\nb\nc\nd"),   // worse
            Round(1, 1, 3, signature: "sha256:0123abcd"), // a hash of the output: nothing to count
            Round(1, 1, 4)                                 // no signature at all
        ];

        Assert.Equal(new RepairPosition(1, 4, 4), RepairLadder.PositionFrom(events));
        Assert.Equal(3, RepairLadder.BestFailing(events));
    }

    [Fact]
    public void A_climb_resets_the_rung_but_the_best_so_far_stays_the_bar_to_beat()
    {
        PlanRunEvent[] events =
        [
            Round(1, 1, 1, signature: "a\nb\nc\nd"),
            new PlanRunEvent(DateTimeOffset.UtcNow, 1, 1, RunEventKind.RungChanged, "standard", "hub", "climb", Rung: 2),
            Round(1, 2, 1, signature: "a\nb\nc"),  // better than the best before the climb: free
            Round(1, 2, 2, signature: "a\nb\nc")   // equal: charged
        ];

        Assert.Equal(new RepairPosition(2, 1, 3), RepairLadder.PositionFrom(events));
    }

    [Theory]
    [InlineData(3, 4, true)]
    [InlineData(4, 4, false)]
    [InlineData(5, 4, false)]
    [InlineData(null, 4, false)]
    [InlineData(3, null, false)]
    [InlineData(null, null, false)]
    public void Only_fewer_failing_names_than_the_best_so_far_is_progress(int? failing, int? best, bool progress)
    {
        Assert.Equal(progress, RepairLadder.Improved(failing, best));
    }

    private static PlanRecord PlanWithOneStep(out PlanStep step)
    {
        step = new PlanStep(1, "fix it", "detail", ["a.cs", "test/a.test.ts"], "npm test", "standard", StepStatus.Running, null, 1, null, null);
        return new PlanRecord("0123456789abcdef0123456789abcdef", "t", "Fix the widget", PlanStatus.Running, null, [], [], [], null, null,
            [step], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null);
    }

    [Fact]
    public void A_follow_up_ends_by_telling_the_model_to_act_before_explaining()
    {
        PlanRecord plan = PlanWithOneStep(out PlanStep step);

        string message = RepairMessages.Build(plan, step, new RepairSubject("FAILED widget::a", 2),
            new RoundComparison(PreviousFailing: [], CurrentFailing: ["widget::a"], SameOutput: false, ChangedFiles: null));

        Assert.Contains(PlanStepPromptProvider.ActFirst, message);
        Assert.True(message.IndexOf(PlanStepPromptProvider.ActFirst, StringComparison.Ordinal) > message.IndexOf("FAILED widget::a", StringComparison.Ordinal),
            "the instruction comes after the failure it is about");
    }

    [Fact]
    public void A_follow_up_says_what_was_fixed_what_is_new_and_what_files_changed_without_repeating_the_task()
    {
        PlanRecord plan = PlanWithOneStep(out PlanStep step);

        string message = RepairMessages.Build(plan, step, new RepairSubject("FAILED widget::b\nFAILED widget::c", 3),
            new RoundComparison(PreviousFailing: ["widget::a", "widget::b"], CurrentFailing: ["widget::b", "widget::c"], SameOutput: false,
                ChangedFiles: ["a.cs"]));

        Assert.Contains("Round 3: the approved check did not pass yet", message);
        Assert.Contains("`npm test`", message);
        Assert.Contains("fixed since the round before: widget::a", message);
        Assert.Contains("new failures: widget::c", message);
        Assert.Contains("still failing: widget::b", message);
        Assert.Contains("files you changed in the last round: a.cs", message);
        Assert.Contains("This step writes its own test, so the test can be the mistake", message);
        Assert.DoesNotContain("Overall goal", message);
        Assert.DoesNotContain("You are carrying out ONE step", message);
        Assert.Contains($"[plan:{plan.Id}]", message);
    }

    [Fact]
    public void A_follow_up_for_a_step_without_its_own_test_says_a_failing_expectation_means_the_rule_is_wrong()
    {
        var step = new PlanStep(1, "fix hours", "detail", ["src/hours.ts"], "npm test", "standard", StepStatus.Running, null, 1, null, null);
        PlanRecord plan = new PlanRecord("0123456789abcdef0123456789abcdef", "t", "Fix the hours", PlanStatus.Running, null, [], [], [], null, null,
            [step], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null);

        string message = RepairMessages.Build(plan, step, new RepairSubject("AssertionError [ERR_ASSERTION]: Expected values to be strictly equal", 2),
            new RoundComparison(PreviousFailing: ["hours::a"], CurrentFailing: ["hours::a"], SameOutput: false, ChangedFiles: ["src/hours.ts"]));

        int hint = message.IndexOf("the rule in your code is wrong", StringComparison.Ordinal);
        Assert.True(hint >= 0, "the rule hint is present");
        Assert.Equal(hint, message.LastIndexOf("the rule in your code is wrong", StringComparison.Ordinal));
        Assert.True(hint > message.IndexOf("Since your last round:", StringComparison.Ordinal),
            "the hint comes after the block about the last round");
        Assert.DoesNotContain("the test can be the mistake", message);
    }

    [Fact]
    public void A_round_that_changed_nothing_is_told_so()
    {
        PlanRecord plan = PlanWithOneStep(out PlanStep step);

        string message = RepairMessages.Build(plan, step,
            new RepairSubject("Exit code: 1\nboom", 2, Handover: "A more capable model (the hub) has taken over this conversation."),
            new RoundComparison([], [], SameOutput: true, ChangedFiles: []));

        Assert.StartsWith("A more capable model (the hub) has taken over this conversation.", message);
        Assert.Contains("the check printed the same as after the round before", message);
        Assert.Contains("you changed no file in the last round", message);
    }

    [Theory]
    [InlineData(true, 6, true, 9, true)]
    [InlineData(true, 6, true, 6, false)]
    [InlineData(true, 6, true, 3, false)]
    [InlineData(true, 6, false, 1, true)]
    [InlineData(false, 3, true, 9, false)]
    [InlineData(false, 3, false, 5, true)]
    public void A_round_is_worse_when_the_code_stops_building_or_more_names_fail(bool bestBuilds, int bestFailures, bool builds, int failures, bool worse) =>
        Assert.Equal(worse, new RoundScore(builds, failures).IsWorseThan(new RoundScore(bestBuilds, bestFailures)));

    [Fact]
    public void A_score_comes_from_the_names_in_the_check_output_and_a_hash_of_it_has_none()
    {
        string tests = "Exit code: 1\nFAILED a\nFAILED b";
        Assert.Equal(new RoundScore(true, 2), RoundScore.Of(PlanFailure.FailureSignature(tests), tests));

        string build = "Exit code: 1\nsrc/a.ts(1,1): error TS2322: nope\nsrc/b.ts(2,2): error TS2345: nope";
        Assert.Equal(new RoundScore(false, 2), RoundScore.Of(PlanFailure.FailureSignature(build), build));

        string syntax = "Exit code: 1\nFAILED parses\nSyntaxError: Unexpected token";
        Assert.Equal(new RoundScore(false, 1), RoundScore.Of(PlanFailure.FailureSignature(syntax), syntax));

        string unnamed = "Exit code: 1\nsomething went wrong in a way no name captures";
        Assert.Null(RoundScore.Of(PlanFailure.FailureSignature(unnamed), unnamed));
    }

    [Fact]
    public void An_undone_round_is_said_in_place_of_the_comparison_with_the_round_before()
    {
        PlanRecord plan = PlanWithOneStep(out PlanStep step);
        var rollback = new RollbackNote(new ScoredRound(3, new RoundScore(true, 9)), new ScoredRound(2, new RoundScore(true, 6)),
            ["widget::b", "widget::c"], ["src/a.ts"]);

        string message = RepairMessages.Build(plan, step, new RepairSubject("FAILED widget::a", 4, Rollback: rollback),
            new RoundComparison(["widget::a"], ["widget::a"], SameOutput: false, ChangedFiles: ["src/a.ts"]));

        Assert.Contains("Round 3 made the check worse, so the fleet undid it: it left 9 failing where round 2 had 6 failing. It broke: widget::b, widget::c.", message);
        Assert.Contains("back as they were after round 2 (src/a.ts)", message);
        Assert.DoesNotContain("Since your last round", message);
        Assert.DoesNotContain("files you changed in the last round", message);
    }

    [Theory]
    [InlineData("package-lock.json", true)]
    [InlineData("web/package-lock.json", true)]
    [InlineData("yarn.lock", true)]
    [InlineData("Cargo.lock", true)]
    [InlineData("pnpm-lock.yaml", true)]
    [InlineData("tsconfig.tsbuildinfo", true)]
    [InlineData("debug.log", true)]
    [InlineData("src/template.ts", false)]
    [InlineData("test/alerts.test.ts", false)]
    [InlineData("src/server/marketHours.ts", false)]
    [InlineData("package.json", false)]
    [InlineData("docs/lockfile.md", false)]
    public void Lock_files_and_build_caches_are_not_progress(string path, bool incidental) =>
        Assert.Equal(incidental, IncidentalFiles.IsIncidentalFile(path));

    // What a test run leaves behind counts as no progress, but is not an "incidental" file: the leftover cleaner and the unlisted-file
    // report must still see it (TestRunLeftoversTests and the unlisted tests hold the other half).
    [Theory]
    [InlineData("test/tmp/alerts-00a1155f-08f0-4b35-a906-c5c082b766ea.json", true)]
    [InlineData("alerts-00a1155f-08f0-4b35-a906-c5c082b766ea.json.tmp", true)]
    [InlineData("data/cache.tmp", true)]
    [InlineData("build/temp/out.json", true)]
    [InlineData(".tmp-x/a.json", true)]
    [InlineData(".tmp-alerts-tests/alerts-one.json", true)]
    [InlineData("src/.tmp/a.json", true)]
    [InlineData("src/.temp-x/a.json", true)]
    [InlineData("src/tmpl/a.json", false)]
    [InlineData(".github/a.yml", false)]
    [InlineData(".tmpfile", false)]
    [InlineData("debug.json", false)]
    [InlineData("package-lock.json", true)]
    [InlineData("src/template.ts", false)]
    [InlineData("test/alerts.test.ts", false)]
    [InlineData("docs/lockfile.md", false)]
    public void Files_a_test_run_leaves_behind_and_incidental_files_are_not_progress(string path, bool notProgress)
    {
        Assert.Equal(notProgress, RepairLadder.IsNotProgress(path));
        Assert.Equal(RepairLadder.IsTestRunLeftover(path) || IncidentalFiles.IsIncidentalFile(path), notProgress);
    }

    [Theory]
    [InlineData("test/tmp/alerts-00a1155f-08f0-4b35-a906-c5c082b766ea.json")]
    [InlineData("alerts-00a1155f-08f0-4b35-a906-c5c082b766ea.json.tmp")]
    [InlineData("build/temp/out.json")]
    public void A_test_run_leftover_is_not_an_incidental_file_so_the_cleaner_and_the_unlisted_report_keep_seeing_it(string path) =>
        Assert.False(IncidentalFiles.IsIncidentalFile(path));

    [Fact]
    public void Failing_names_are_read_back_from_a_stored_signature_and_a_hash_has_none()
    {
        Assert.Equal(["widget::a", "widget::b"], RepairMessages.FailingNames("widget::a\nwidget::b"));
        Assert.Empty(RepairMessages.FailingNames("sha256:abcdef"));
        Assert.Empty(RepairMessages.FailingNames(null));
    }

    [Fact]
    public void The_brief_lists_the_rounds_oldest_first_with_the_machine_the_files_and_what_the_model_said()
    {
        PlanRunEvent[] events =
        [
            new(DateTimeOffset.UtcNow, 1, 1, RunEventKind.AttemptEnded, "standard", "worker-a", "Model finished after 12 s: Added the guard.", "worker-a", Rung: 1, Round: 1),
            Round(1, 1, 1, signature: "widget::a\nwidget::b", files: ["src/a.ts", "test/a.test.ts"]),
            Round(1, 1, 2, "NoOp", signature: "widget::a\nwidget::b", node: "hub")
        ];

        string brief = RepairMessages.Brief(events);

        Assert.Contains("- Round 1 on worker-a: changed src/a.ts, test/a.test.ts; the check then failed on widget::a, widget::b. It said: \"Added the guard.\"", brief);
        Assert.Contains("- Round 2 on hub: changed no file; the check then failed on widget::a, widget::b.", brief);
        Assert.Contains("Files changed so far: src/a.ts, test/a.test.ts.", brief);
        Assert.EndsWith("before you edit anything.\n", brief.Replace("\r\n", "\n"));
        Assert.Equal(string.Empty, RepairMessages.Brief([Round(1, 1, null, "Infra")]));
    }

    [Fact]
    public void The_brief_says_the_test_may_be_the_wrong_part_after_three_code_only_rounds_with_the_same_failures()
    {
        PlanRunEvent[] events =
        [
            Round(1, 1, 1, signature: "widget::a", files: ["src/a.ts"]),
            Round(1, 1, 2, signature: "widget::a", files: ["src/a.ts"]),
            Round(1, 1, 3, "Stall", signature: "widget::a"),
            Round(1, 3, 1, signature: "widget::a", files: ["src/b.ts"])
        ];

        string brief = RepairMessages.Brief(events);

        Assert.Contains("In the last 3 rounds only code changed and the same tests still fail.", brief);
        Assert.Contains("a test you wrote in this step may be the wrong part", brief);
        Assert.Contains("change the test, not the code", brief);
    }

    [Fact]
    public void The_brief_does_not_doubt_the_test_when_a_round_changed_a_test_or_the_failures_changed()
    {
        PlanRunEvent[] withTestEdit =
        [
            Round(1, 1, 1, signature: "widget::a", files: ["test/a.test.ts"]),
            Round(1, 1, 2, signature: "widget::a", files: ["src/a.ts"]),
            Round(1, 1, 3, signature: "widget::a", files: ["src/a.ts"])
        ];
        PlanRunEvent[] progress =
        [
            Round(1, 1, 1, signature: "widget::a\nwidget::b", files: ["src/a.ts"]),
            Round(1, 1, 2, signature: "widget::a", files: ["src/a.ts"]),
            Round(1, 1, 3, signature: "widget::b", files: ["src/a.ts"])
        ];
        PlanRunEvent[] tooFew =
        [
            Round(1, 1, 1, signature: "widget::a", files: ["src/a.ts"]),
            Round(1, 1, 2, signature: "widget::a", files: ["src/a.ts"])
        ];

        Assert.DoesNotContain("may be the wrong part", RepairMessages.Brief(withTestEdit));
        Assert.DoesNotContain("may be the wrong part", RepairMessages.Brief(progress));
        Assert.DoesNotContain("may be the wrong part", RepairMessages.Brief(tooFew));
    }
}
