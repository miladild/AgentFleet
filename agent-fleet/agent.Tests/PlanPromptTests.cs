using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

public sealed class PlanPromptTests : PlanTestBase
{
    private PlanRecord NewApproved(string? verify = "node --test") =>
        Store.Approve(NewPlan(Step("build it", verify: verify)).Id)!;

    [Fact]
    public void A_step_with_a_check_tells_the_model_to_run_that_check_itself_first()
    {
        PlanRecord plan = NewApproved();

        string prompt = PlanPromptComposition.BuildPrompt(plan, plan.Steps[0], 1, null);

        Assert.Contains("Run the check yourself", prompt);
    }

    [Fact]
    public void A_step_without_a_check_does_not_ask_for_one()
    {
        PlanRecord plan = NewApproved(verify: null);

        string prompt = PlanPromptComposition.BuildPrompt(plan, plan.Steps[0], 1, null);

        Assert.DoesNotContain("Run the check yourself", prompt);
        Assert.Contains("no automatic check", prompt);
    }

    [Fact]
    public void A_retry_says_the_cause_may_lie_in_an_earlier_steps_file()
    {
        PlanRecord plan = NewApproved();

        string prompt = PlanPromptComposition.BuildPrompt(plan, plan.Steps[0], 2, "Exit code: 1\nexpected 3 got 2");

        Assert.Contains("expected 3 got 2", prompt);
        Assert.Contains("an earlier step wrote", prompt);
        Assert.DoesNotContain("keeps the process alive", prompt);
        Assert.DoesNotContain("the test can be the mistake", prompt);
    }

    [Fact]
    public void A_retry_of_a_step_that_writes_its_own_test_says_the_test_can_be_wrong()
    {
        PlanRecord plan = Store.Approve(NewPlan(new PlanStepInput("holidays", "d", ["src/marketHours.ts", "test/marketHours.test.ts"], "node --test", "heavy")).Id)!;

        Assert.Contains("the test can be the mistake", PlanPromptComposition.BuildPrompt(plan, plan.Steps[0], 2, "Exit code: 1\n✖ session"));
        Assert.DoesNotContain("the test can be the mistake", PlanPromptComposition.BuildPrompt(plan, plan.Steps[0], 1, null));
    }

    [Fact]
    public void A_retry_of_a_step_without_its_own_test_says_a_failing_expectation_means_the_rule_is_wrong()
    {
        PlanRecord plan = Store.Approve(NewPlan(new PlanStepInput("hours", "d", ["src/hours.ts"], "node --test", "heavy")).Id)!;

        string prompt = PlanPromptComposition.BuildPrompt(plan, plan.Steps[0], 2,
            "AssertionError [ERR_ASSERTION]: Expected values to be strictly equal");

        Assert.Single(Occurrences(prompt, "the rule in your code is wrong"));
        Assert.DoesNotContain("the test can be the mistake", prompt);
    }

    [Fact]
    public void A_retry_of_a_step_that_writes_its_own_test_does_not_add_the_rule_hint()
    {
        PlanRecord plan = Store.Approve(NewPlan(new PlanStepInput("hours", "d", ["src/hours.ts", "test/hours.test.ts"], "node --test", "heavy")).Id)!;

        string prompt = PlanPromptComposition.BuildPrompt(plan, plan.Steps[0], 2,
            "AssertionError [ERR_ASSERTION]: Expected values to be strictly equal");

        Assert.DoesNotContain("the rule in your code is wrong", prompt);
        Assert.Contains("the test can be the mistake", prompt);
    }

    [Fact]
    public void A_retry_without_a_comparison_in_the_failure_does_not_add_the_rule_hint()
    {
        PlanRecord plan = Store.Approve(NewPlan(new PlanStepInput("hours", "d", ["src/hours.ts"], "node --test", "heavy")).Id)!;

        string prompt = PlanPromptComposition.BuildPrompt(plan, plan.Steps[0], 2, "Error: Cannot find module './x'");

        Assert.DoesNotContain("the rule in your code is wrong", prompt);
    }

    [Theory]
    [InlineData("expected 3 got 2")]
    [InlineData("EXPECTED 3 GOT 2")]
    [InlineData("AssertionError: boom")]
    [InlineData("ASSERTIONERROR: boom")]
    [InlineData("1 !== 2")]
    [InlineData("received 1, to equal 2")]
    [InlineData("TO EQUAL 2")]
    [InlineData("expect(x).toBe(2)")]
    [InlineData("EXPECT(X).TOBE(2)")]
    [InlineData("assert.strictEqual(a, b)")]
    [InlineData("ASSERT.STRICTEQUAL(a, b)")]
    public void Each_comparison_word_in_a_failure_adds_the_rule_hint(string failure)
    {
        PlanRecord plan = Store.Approve(NewPlan(new PlanStepInput("hours", "d", ["src/hours.ts"], "node --test", "heavy")).Id)!;

        string prompt = PlanPromptComposition.BuildPrompt(plan, plan.Steps[0], 2, failure);

        Assert.Single(Occurrences(prompt, "the rule in your code is wrong"));
    }

    private static List<int> Occurrences(string text, string needle)
    {
        var found = new List<int>();
        for (int at = text.IndexOf(needle, StringComparison.Ordinal); at >= 0; at = text.IndexOf(needle, at + needle.Length, StringComparison.Ordinal))
        {
            found.Add(at);
        }
        return found;
    }

    [Fact]
    public void A_retry_after_a_call_that_was_too_long_to_finish_says_to_write_less_per_call()
    {
        PlanRecord plan = NewApproved();

        // No command was running, so the hint about a process that stays alive would be wrong here.
        string prompt = PlanPromptComposition.BuildPrompt(plan, plan.Steps[0], 2,
            "A model call got no reply within 15 minutes: what it was writing was too long to finish, and is lost.");

        Assert.Contains("Write less in each call", prompt);
        Assert.DoesNotContain("keeps the process alive", prompt);
    }

    [Theory]
    [InlineData("Error: command exceeded the 120s timeout and was killed.")]
    [InlineData("The attempt ran out of time after 20 minutes.")]
    public void A_retry_after_a_hang_points_at_what_keeps_a_process_alive(string failure)
    {
        PlanRecord plan = NewApproved();

        string prompt = PlanPromptComposition.BuildPrompt(plan, plan.Steps[0], 2, failure);

        Assert.Contains("keeps the process alive", prompt);
    }

    [Fact]
    public void A_retry_after_the_windows_server_close_crash_says_to_read_every_response_before_the_server_closes()
    {
        PlanRecord plan = NewApproved();

        string prompt = PlanPromptComposition.BuildPrompt(plan, plan.Steps[0], 2,
            "Assertion failed: !(handle->flags & UV_HANDLE_CLOSING), file src\\win\\async.c, line 94");

        Assert.Contains("crashed while Node was exiting: a connection was still closing on Windows", prompt);
        Assert.Contains("await response.text()", prompt);
        Assert.Contains("await new Promise(resolve => server.close(resolve))", prompt);
        Assert.Contains("AbortSignal.timeout", prompt);
        Assert.Contains("do not use process.exit", prompt);
        Assert.DoesNotContain("keep-alive", prompt);
        Assert.DoesNotContain("closeAllConnections", prompt);
    }

    [Fact]
    public void A_retry_after_an_ordinary_failure_does_not_mention_closing_server_connections()
    {
        PlanRecord plan = NewApproved();

        string prompt = PlanPromptComposition.BuildPrompt(plan, plan.Steps[0], 2, "AssertionError: expected 1 to equal 2");

        Assert.DoesNotContain("closeAllConnections", prompt);
    }

    [Fact]
    public void A_retry_after_reading_a_property_of_undefined_says_to_check_where_the_value_comes_from_and_when_events_are_awaited()
    {
        PlanRecord plan = NewApproved();

        string prompt = PlanPromptComposition.BuildPrompt(plan, plan.Steps[0], 2,
            "TypeError: Cannot read properties of undefined (reading 'fired')");

        Assert.Contains("register the wait first", prompt);
        Assert.Contains("Print the value", prompt);
    }

    [Fact]
    public void A_retry_after_an_ordinary_failure_does_not_mention_registering_an_event_wait()
    {
        PlanRecord plan = NewApproved();

        string prompt = PlanPromptComposition.BuildPrompt(plan, plan.Steps[0], 2, "AssertionError: expected 1 to equal 2");

        Assert.DoesNotContain("register the wait first", prompt);
    }

    // Replies with the given texts in turn and remembers what it was sent.
    private sealed class Replies(params string[] texts) : Microsoft.Extensions.AI.IChatClient
    {
        public readonly List<List<Microsoft.Extensions.AI.ChatMessage>> Sent = [];

        public Task<Microsoft.Extensions.AI.ChatResponse> GetResponseAsync(IEnumerable<Microsoft.Extensions.AI.ChatMessage> messages, Microsoft.Extensions.AI.ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Sent.Add(messages.ToList());
            return Task.FromResult(new Microsoft.Extensions.AI.ChatResponse(new Microsoft.Extensions.AI.ChatMessage(Microsoft.Extensions.AI.ChatRole.Assistant, texts[Sent.Count - 1])));
        }

        public async IAsyncEnumerable<Microsoft.Extensions.AI.ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<Microsoft.Extensions.AI.ChatMessage> messages, Microsoft.Extensions.AI.ChatOptions? options = null, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Microsoft.Extensions.AI.ChatResponse response = await GetResponseAsync(messages, options, cancellationToken);
            yield return new Microsoft.Extensions.AI.ChatResponseUpdate(Microsoft.Extensions.AI.ChatRole.Assistant, response.Text);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    [Fact]
    public async Task A_step_whose_model_did_nothing_is_asked_once_more_in_the_same_session()
    {
        var idle = new Replies("", "Added the backoff.");
        StepAgentReply summary = await new FleetStepAgent(new Microsoft.Agents.AI.ChatClientAgent(idle)).RunStepAsync("Do step 3.", "standard", default);

        Assert.Equal("Added the backoff.", summary.Text);
        Assert.Equal(2, idle.Sent.Count);
        Assert.Contains("Do step 3.", idle.Sent[1].Select(message => message.Text)); // same session: the step is still there
        Assert.Equal(FleetStepAgent.Nudge, idle.Sent[1][^1].Text);

        // A reply in words that called no tool at all did no work either (measured: a worker wrote the right diagnosis of its
        // failing tests and stopped there), so it is asked once more too.
        var narrating = new Replies("The problem is that the tests expect lowercase.", "Fixed it.");
        StepAgentReply narrated = await new FleetStepAgent(new Microsoft.Agents.AI.ChatClientAgent(narrating)).RunStepAsync("Do step 4.", "light", default);
        Assert.Equal("Fixed it.", narrated.Text);
        Assert.Equal(2, narrating.Sent.Count);
        Assert.Equal(FleetStepAgent.Nudge, narrating.Sent[1][^1].Text);
    }

    [Fact]
    public async Task A_conversation_with_a_role_is_not_a_step_and_is_never_nudged()
    {
        // The reviewer and the check auditor answer in words: a reply with no tool call is their result.
        var reviewer = new Replies("PASS - the code does what the step says.");
        StepAgentReply reply = await new FleetStepAgent(new Microsoft.Agents.AI.ChatClientAgent(reviewer))
            .OpenSession(PlanRunnerToolPolicy.StepReviewRole).SendAsync("Review step 1.", "heavy", null, default);

        Assert.Equal("PASS - the code does what the step says.", reply.Text);
        Assert.Single(reviewer.Sent);
    }

    [Fact]
    public void Every_round_message_and_the_nudge_tell_the_model_to_act_before_explaining()
    {
        PlanRecord plan = NewApproved();

        Assert.Contains(PlanStepPromptProvider.ActFirst, PlanPromptComposition.BuildPrompt(plan, plan.Steps[0], 1, null));
        Assert.Contains(PlanStepPromptProvider.ActFirst, PlanPromptComposition.BuildPrompt(plan, plan.Steps[0], 2, "Exit code: 1"));
        Assert.Contains(PlanStepPromptProvider.ActFirst, FleetStepAgent.Nudge);
    }

    [Fact]
    public void A_steps_commands_run_in_its_project_folder_and_the_prompt_says_so()
    {
        PlanRecord plan = Store.Approve(Store.Create(new PlanDraft("Board", "Test it", PlansDirectory, [], [], [], null, null, [Step("add a runner")])).Id)!;
        string prompt = PlanPromptComposition.BuildPrompt(plan, plan.Steps[0], 1, null);
        var tools = new PlanTools(Store, new FakeValidator(code => new DiagramCheck(true, true, code, null)), (_, _, _) => Task.FromResult("Exit code: 0"));

        Assert.Equal(PlansDirectory, tools.StepWorkingDirectory([new Microsoft.Extensions.AI.ChatMessage(Microsoft.Extensions.AI.ChatRole.User, prompt)]));
        Assert.Null(tools.StepWorkingDirectory([new Microsoft.Extensions.AI.ChatMessage(Microsoft.Extensions.AI.ChatRole.User, "hello")]));
        Assert.Contains("run_command runs in the project folder", prompt);
        Assert.Contains("Never install anything globally", prompt);

        // A plan whose folder is gone gives no folder rather than a wrong one.
        PlanRecord elsewhere = Store.Approve(NewPlan(Step("x")).Id)!;
        Assert.Null(tools.StepWorkingDirectory([new Microsoft.Extensions.AI.ChatMessage(Microsoft.Extensions.AI.ChatRole.User, PlanPromptComposition.BuildPrompt(elsewhere, elsewhere.Steps[0], 1, null))]));
    }

    [Theory]
    [InlineData("windows", "Windows PowerShell 5.1 for ordinary commands; && and || chains use cmd.exe")]
    [InlineData("linux", "bash")]
    public void Worker_prompts_use_the_worker_shell_and_hide_the_hub_path(string platform, string shell)
    {
        PlanRecord plan = NewApproved();

        string prompt = PlanPromptComposition.BuildPrompt(
            plan, plan.Steps[0], 1, null, workerWorkspace: true, workerMachine: "worker-test", workerPlatform: platform);

        Assert.Contains("isolated workspace of the selected worker", prompt);
        Assert.Contains("Use project-relative paths", prompt);
        Assert.Contains(shell, prompt);
        if (platform == "linux")
        {
            // A model on a Linux worker wrote "> nul" and left a file by that name (measured on a worker).
            Assert.Contains("/dev/null", prompt);
        }

        Assert.DoesNotContain(plan.WorkingDirectory!, prompt);
        Assert.DoesNotContain("Project folder:", prompt);
    }

    [Fact]
    public void A_long_check_output_keeps_every_failing_test_and_the_totals_ahead_of_its_end()
    {
        string[] holidays = ["Good Friday 2026", "Independence Day 2026", "Juneteenth 2026", "Thanksgiving 2026"];
        string Failure(string name) =>
            $"✖ {name} (0.4ms)\n  AssertionError [ERR_ASSERTION]: Expected values to be strictly equal:\n\n  false !== true\n\n" +
            string.Concat(Enumerable.Range(0, 12).Select(frame => $"      at Test.run (node:internal/test_runner/test:{frame}:25)\n")) +
            "  {\n    code: 'ERR_ASSERTION',\n    actual: false,\n    expected: true\n  }\n";
        string output = "Exit code: 1\n--- stdout ---\n✔ market session - pre-market (1ms)\n" +
                        string.Concat(holidays.Select(Failure)) + "ℹ tests 11\nℹ pass 7\nℹ fail 4\n\n✖ failing tests:\n\n" +
                        string.Concat(holidays.Select(Failure));

        string shown = PlanTools.ShortenCheckOutput(output);

        Assert.True(output.Length > 2500);
        Assert.All(holidays, name => Assert.Contains($"✖ {name}", shown[..shown.IndexOf("The end of the output", StringComparison.Ordinal)]));
        Assert.Contains("ℹ fail 4", shown);
        Assert.DoesNotContain("✔ market session", shown[..shown.IndexOf("The end of the output", StringComparison.Ordinal)]);
        Assert.EndsWith(output[^200..], shown);
        Assert.Equal("Exit code: 0\nshort", PlanTools.ShortenCheckOutput("Exit code: 0\nshort"));
    }

    [Fact]
    public void The_planner_is_told_a_check_must_exercise_behavior_and_finish_on_its_own()
    {
        string directive = PlanGate.PlanningDirective(null);

        Assert.Contains("exercises the step's", directive);
        Assert.Contains("must finish on its own", directive);
    }

    [Fact]
    public void Prompts_name_the_machines_own_platform_not_a_fixed_one()
    {
        PlanRecord plan = NewApproved();

        string runnerPrompt = PlanPromptComposition.BuildPrompt(plan, plan.Steps[0], 1, null);
        string planning = PlanGate.PlanningInstructions(null);

        Assert.Contains(HubPlatform.Name, runnerPrompt);
        Assert.Contains(HubPlatform.Name, planning);
    }

    [Fact]
    public async Task The_shell_tool_runs_a_command_with_a_pipe_on_this_platform()
    {
        var options = HubShellOptions.Load(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());

        string result = await HubShellTools.RunCommandAsync(
            "echo one && echo two", null, new HubShellSettings(options, NullLogger.Instance), default);

        Assert.Contains("Exit code: 0", result);
        Assert.Contains("one", result);
        Assert.Contains("two", result);
    }

    [Fact]
    public async Task The_shell_tool_reads_a_commands_UTF8_output_as_UTF8()
    {
        var options = HubShellOptions.Load(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        string file = Path.Combine(PlansDirectory, "marks.txt");
        File.WriteAllText(file, "✖ Juneteenth 2026\n✔ pre-market\n", new System.Text.UTF8Encoding(false));

        string result = await HubShellTools.RunCommandAsync(
            OperatingSystem.IsWindows() ? $"type \"{file}\"" : $"cat \"{file}\"", null, new HubShellSettings(options, NullLogger.Instance), default);

        Assert.Contains("✖ Juneteenth 2026", result);
        Assert.Contains("✔ pre-market", result);
    }
}
