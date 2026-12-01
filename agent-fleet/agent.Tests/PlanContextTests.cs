using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using static AgentFleet.Tests.TestDoubles;

namespace AgentFleet.Tests;

public sealed class PlanContextTests : ContextTestBase
{

    private FleetPlanStore Plans { get; set; }

    private readonly string _project;

    public PlanContextTests()
    {
        Plans = new FleetPlanStore(Configuration);
        _project = Path.Combine(Root, "project");
        Directory.CreateDirectory(_project);
    }

    private string File1 => Path.Combine(_project, "a.txt");

    private PlanRunner Runner(FakeStepAgent agent, FleetPlanStore? plans = null, TimeSpan? timeout = null, bool gitSeesFiles = false)
    {
        plans ??= Plans;
        // By default git sees nothing here. With gitSeesFiles it is git as the runner sees it over the real project folder:
        // every file in it is "changed or new", so a file the model writes shows up in the runner's before and after snapshots
        // (see PlanRepairTests.RepairTools).
        var tools = new PlanTools(plans, Valid, (command, _, _) => Task.FromResult(command switch
        {
            _ when !gitSeesFiles => "Exit code: 0\n--- stdout ---\nok",
            "git rev-parse --show-toplevel" => $"Exit code: 0\n--- stdout ---\n{_project}",
            "git rev-parse HEAD" => "Exit code: 0\n--- stdout ---\nabc123",
            _ when command.Contains("--untracked-files=all", StringComparison.Ordinal) =>
                "Exit code: 0\n--- stdout ---\n" + string.Join("\n",
                    Directory.GetFiles(_project, "*", SearchOption.AllDirectories)
                        .Select(file => "?? " + Path.GetRelativePath(_project, file).Replace('\\', '/'))),
            _ => "Exit code: 0\n--- stdout ---\nok"
        }), Journal);
        return new PlanRunnerBuilder(plans).WithAgent(agent).WithTools(tools).WithAttemptTimeout(timeout)
            .WithRecorder(new PlanContextRecorder(Store, plans, NullLogger.Instance)).WithJournal(Journal).Build();
    }

    private PlanRecord Approved(FleetPlanStore plans, params PlanStepInput[] steps)
    {
        PlanRecord plan = plans.Create(new PlanDraft("Rate limiting", "Limit login attempts", _project, ["requests are keyed by address"], [], ["shared NAT"], null, null, steps));
        return plans.Approve(plan.Id, autoRetries: 0)!;
    }

    private static PlanStepInput Step(string title, string file, string? tier = "standard", bool retrySafe = false) =>
        new(title, "detail of " + title, [file], "check", tier, RetrySafe: retrySafe);

    [Fact]
    public async Task Step_two_receives_what_step_one_decided_handed_over_and_produced()
    {
        PlanRecord plan = Approved(Plans, Step("Write the limiter", "a.txt"), Step("Write the tests", "b.txt"));
        string? injectedForStepTwo = null;
        var agent = new FakeStepAgent((prompt, _, _) =>
        {
            if (prompt.Contains("(1 of 2)"))
            {
                File.WriteAllText(File1, "class Limiter {}");
                Journal.RecordDecision("Use a token bucket, refilled once a second", "simplest correct option");
            }
            else
            {
                injectedForStepTwo = Journal.BuildInjection("worker1");
                File.WriteAllText(Path.Combine(_project, "b.txt"), "tests");
            }

            return Task.FromResult("Done.\n\n_— via worker1_");
        });

        await Runner(agent).RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Plans.Get(plan.Id)!.Status);
        Assert.NotNull(injectedForStepTwo);
        Assert.Contains("token bucket", injectedForStepTwo);
        Assert.Contains("Handoff from step 1 on worker1", injectedForStepTwo);
        Assert.Contains("Do step 2, Write the tests", injectedForStepTwo);
        Assert.Contains(File1, injectedForStepTwo, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("unchanged", injectedForStepTwo);
        Assert.Contains("requests are keyed by address", injectedForStepTwo);

        string contextId = Plans.Get(plan.Id)!.ContextId!;
        Assert.True(FleetRequestContext.IsValidContextId(contextId));
        Assert.Equal(2, Store.ListHandoffs(contextId, 10).Count);
        Assert.Equal(2, Store.EventsOfKinds(contextId, [FleetContextEventKind.Verification], 10).Count);
        Assert.Equal(2, Store.ListArtifacts(contextId).Count);
        Assert.All(Store.ListTasks(contextId).Where(t => t.Kind == "step"), t => Assert.Equal(StepStatus.Done, t.Status));
        Assert.Equal(PlanStatus.Done, Store.ListTasks(contextId).Single(t => t.Kind == "plan").Status);
        Assert.NotNull(Store.LatestCheckpoint(contextId));
    }

    [Fact]
    public void A_recovered_check_failure_and_runtime_error_are_in_the_next_agents_handoff()
    {
        PlanRecord plan = Approved(Plans, Step("Fix the check", "a.txt"), Step("Continue the work", "b.txt"));
        var recorder = new PlanContextRecorder(Store, Plans, NullLogger.Instance);
        string contextId = recorder.ResolveContext(plan)!;
        recorder.RunStarted(contextId, plan, continuing: false);
        PlanStep first = plan.Steps[0];
        string taskId = FleetPlanContext.StepTaskId(plan.Id, first.Id);

        using (Scope(contextId, taskId))
        {
            Journal.RecordError("worker1", "tool", "run_command returned exit code 1");
        }

        recorder.CheckResult(contextId, plan, first, attempt: 1, passed: false, output: "expected output was missing", node: "worker1");
        long passed = recorder.CheckResult(contextId, plan, first, attempt: 2, passed: true, output: "all good", node: "hub")!.Value;
        recorder.StepDone(contextId, plan, first, passed, "hub");

        string nextTask = FleetPlanContext.StepTaskId(plan.Id, plan.Steps[1].Id);
        using (Scope(contextId, nextTask))
        {
            string? injected = Journal.BuildInjection("worker2");
            Assert.Contains("run_command returned exit code 1", injected);
            Assert.Contains("FAILED check - expected output was missing", injected);
            Assert.Contains("check` passed", injected);
        }

        HandoffEnvelope handoff = Store.ListHandoffs(contextId, 10).Single().Envelope;
        Assert.Contains(Store.EventsOfKinds(contextId, [FleetContextEventKind.Error], 10).Single().Id, handoff.SourceEventIds);
        Assert.Contains(Store.EventsOfKinds(contextId, [FleetContextEventKind.Verification], 10).Single(e => ContextText.Bool(e.Payload, "passed") == false).Id, handoff.SourceEventIds);
    }

    [Fact]
    public async Task A_file_changed_outside_the_plan_between_steps_is_flagged_to_the_next_agent_and_noted()
    {
        PlanRecord plan = Approved(Plans, Step("Create a", "a.txt"), Step("Unrelated work", "b.txt"), Step("Use a", "c.txt"));
        string? injectedForStepThree = null;
        var agent = new FakeStepAgent((prompt, _, _) =>
        {
            if (prompt.Contains("(1 of 3)"))
            {
                File.WriteAllText(File1, "original");
            }
            else if (prompt.Contains("(2 of 3)"))
            {
                File.WriteAllText(File1, "edited behind the record's back");
                File.WriteAllText(Path.Combine(_project, "b.txt"), "step two's own file");
            }
            else
            {
                injectedForStepThree = Journal.BuildInjection("hub");
                File.WriteAllText(Path.Combine(_project, "c.txt"), "step three's own file");
            }

            return Task.FromResult("ok");
        });

        await Runner(agent).RunPlanAsync(plan.Id, default);

        Assert.Contains("CHANGED since it was recorded", injectedForStepThree);
        string contextId = Plans.Get(plan.Id)!.ContextId!;
        FleetContextEvent note = Assert.Single(Store.EventsOfKinds(contextId, [FleetContextEventKind.ArtifactDiverged], 10), e => ContextText.Bool(e.Payload, "exists") == true);
        Assert.NotEqual(ContextText.String(note.Payload, "recordedSha256"), ContextText.String(note.Payload, "currentSha256"));
    }

    [Fact]
    public async Task A_file_that_vanishes_between_steps_is_reported_missing()
    {
        PlanRecord plan = Approved(Plans, Step("Create a", "a.txt"), Step("Remove a", "b.txt"), Step("Use a", "c.txt"));
        string? injectedForStepThree = null;
        var agent = new FakeStepAgent((prompt, _, _) =>
        {
            if (prompt.Contains("(1 of 3)"))
            {
                File.WriteAllText(File1, "original");
            }
            else if (prompt.Contains("(2 of 3)"))
            {
                File.Delete(File1);
                File.WriteAllText(Path.Combine(_project, "b.txt"), "step two's own file");
            }
            else
            {
                injectedForStepThree = Journal.BuildInjection("hub");
                File.WriteAllText(Path.Combine(_project, "c.txt"), "step three's own file");
            }

            return Task.FromResult("ok");
        });

        await Runner(agent).RunPlanAsync(plan.Id, default);

        Assert.Contains("MISSING now", injectedForStepThree);
        Assert.Contains(Store.VerifyArtifacts(Plans.Get(plan.Id)!.ContextId!), v => !v.Exists);
    }

    [Fact]
    public async Task A_plan_proposed_in_a_chat_runs_inside_that_chats_context_with_its_decisions()
    {
        string chat = NewContextId();
        var planTools = new PlanTools(Plans, Valid, (_, _, _) => Task.FromResult("Exit code: 0"), Journal);
        JsonElement steps = JsonSerializer.SerializeToElement(new[]
        {
            new { title = "Only step", detail = "do it", files = new[] { "a.txt" }, verify = "dotnet build", tier = "standard" }
        });
        using (Scope(chat))
        {
            Journal.RecordDecision("Do not touch the public API", "another team depends on it", "constraint");
            await planTools.ProposePlanAsync("Add a limiter", "Limit logins", _project, null, null, null, null, steps, default);
        }

        PlanRecord plan = Plans.List().Select(s => Plans.Get(s.Id)!).Single();
        Assert.Equal(chat, plan.ContextId);
        Plans.Approve(plan.Id, autoRetries: 0);
        string? injected = null;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            injected = Journal.BuildInjection("hub");
            File.WriteAllText(File1, "created");
            return Task.FromResult("ok");
        });

        await Runner(agent).RunPlanAsync(plan.Id, default);

        Assert.Contains("Do not touch the public API", injected);
        Assert.Contains(Store.ListTasks(chat), t => t.Kind == "plan");
    }

    [Fact]
    public async Task A_chat_keeps_its_own_title_when_a_plan_runs_in_it_and_a_plans_own_context_is_named_after_it()
    {
        string chat = NewContextId();
        Store.UpsertMessages(chat, "My rate limiter chat", Messages(("m1", "user", "add a limiter")));
        PlanRecord inChat = Approved(Plans, Step("Only step", "a.txt"));
        Plans.Update(inChat.Id, p => p with { ContextId = chat });
        PlanRecord alone = Approved(Plans, Step("Other step", "b.txt"));

        var agent = new FakeStepAgent((prompt, _, _) =>
        {
            File.WriteAllText(Path.Combine(_project, prompt.Contains("Other step") ? "b.txt" : "a.txt"), "x");
            return Task.FromResult("ok");
        });
        await Runner(agent).RunPlanAsync(inChat.Id, default);
        await Runner(agent).RunPlanAsync(alone.Id, default);

        Assert.Equal("My rate limiter chat", Store.GetContext(chat)!.Title);
        Assert.StartsWith("Plan: ", Store.GetContext(Plans.Get(alone.Id)!.ContextId!)!.Title);
    }

    [Fact]
    public async Task After_a_backend_restart_the_plan_resumes_in_the_same_context_with_the_handoff_intact()
    {
        // Step two only writes one file, so it is marked safe to replay: without that mark an interrupted step waits for
        // the user (see the test below).
        PlanRecord plan = Approved(Plans, Step("Step one", "a.txt"), Step("Step two", "b.txt", retrySafe: true));
        using var shutdown = new CancellationTokenSource();
        var firstRun = new FakeStepAgent((prompt, _, _) =>
        {
            if (prompt.Contains("(1 of 2)"))
            {
                File.WriteAllText(File1, "one");
                Journal.RecordDecision("Keep everything in one module", null);
                return Task.FromResult("ok");
            }

            shutdown.Cancel();
            throw new OperationCanceledException(shutdown.Token);
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Runner(firstRun).RunPlanAsync(plan.Id, shutdown.Token));
        string contextId = Plans.Get(plan.Id)!.ContextId!;
        Assert.Equal(PlanStatus.Running, Plans.Get(plan.Id)!.Status);

        // The backend starts again: nothing but the files on disk survives.
        SqliteConnection.ClearAllPools();
        Restart();
        Plans = new FleetPlanStore(Configuration);
        string? injected = null;
        var secondRun = new FakeStepAgent((_, _, _) =>
        {
            injected = Journal.BuildInjection("hub");
            File.WriteAllText(Path.Combine(_project, "b.txt"), "step two");
            return Task.FromResult("ok");
        });

        await Runner(secondRun, Plans).RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Plans.Get(plan.Id)!.Status);
        Assert.Equal(contextId, Plans.Get(plan.Id)!.ContextId);
        Assert.Contains("Keep everything in one module", injected);
        Assert.Contains("Handoff from step 1", injected);
        Assert.Contains(Store.EventsOfKinds(contextId, [FleetContextEventKind.PlanTransition], 50),
            e => ContextText.String(e.Payload, "note")!.Contains("resumed", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task After_a_backend_restart_a_step_not_marked_safe_to_replay_waits_for_the_user_and_then_goes_on()
    {
        PlanRecord plan = Approved(Plans, Step("Step one", "a.txt"), Step("Step two", "b.txt"));
        using var shutdown = new CancellationTokenSource();
        var firstRun = new FakeStepAgent((prompt, _, _) =>
        {
            if (prompt.Contains("(1 of 2)"))
            {
                File.WriteAllText(File1, "one");
                return Task.FromResult("ok");
            }

            shutdown.Cancel();
            throw new OperationCanceledException(shutdown.Token);
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Runner(firstRun).RunPlanAsync(plan.Id, shutdown.Token));

        SqliteConnection.ClearAllPools();
        Restart();
        Plans = new FleetPlanStore(Configuration);
        var secondRun = new FakeStepAgent((_, _, _) =>
        {
            File.WriteAllText(Path.Combine(_project, "b.txt"), "step two");
            return Task.FromResult("ok");
        });

        await Runner(secondRun, Plans).RunPlanAsync(plan.Id, default);

        // Nothing is replayed on its own: the plan pauses with the reason, and the model is not called.
        PlanRecord paused = Plans.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Blocked, paused.Status);
        Assert.Empty(secondRun.Calls);
        Assert.Contains("not marked safe to replay", paused.Steps[1].Note);
        Assert.Contains(paused.Events!, e => e.Kind == RunEventKind.PlanBlocked && e.StepId == 2);

        // The user has looked and approves another run: the step goes again and the plan finishes.
        Plans.Approve(plan.Id, autoRetries: 0);
        await Runner(secondRun, Plans).RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Plans.Get(plan.Id)!.Status);
        Assert.Single(secondRun.Calls);
    }

    [Fact]
    public void Deleting_a_chat_a_plan_runs_in_only_hides_it_and_keeps_the_record()
    {
        string chat = NewContextId();
        Store.UpsertMessages(chat, "Chat with a plan", Messages(("m1", "user", "add a limiter")));
        PlanRecord plan = Approved(Plans, Step("Only step", "a.txt"));
        Plans.Update(plan.Id, p => p with { ContextId = chat });
        Store.UpsertTask(chat, FleetPlanContext.PlanTaskId(plan.Id), "plan", PlanStatus.Approved, plan.Title);

        Assert.True(Plans.UsesContext(chat));
        Assert.False(Plans.UsesContext(NewContextId()));

        Assert.True(Store.ClearMessages(chat));

        Assert.DoesNotContain(Store.ListSessions(), s => s.Id == chat);
        Assert.NotNull(Store.GetContext(chat));
        Assert.Single(Store.ListTasks(chat));
        Assert.NotEmpty(Store.AllEvents(chat));
    }

    [Fact]
    public async Task Every_model_call_of_a_step_is_recorded_under_that_steps_task()
    {
        PlanRecord plan = Approved(Plans, Step("Only step", "a.txt"));
        var agent = new FakeStepAgent((_, _, _) =>
        {
            Journal.RecordRoute("worker1", "standard", "Off", "plan step");
            Journal.RecordToolExecution("c1", "write_file", "{\"path\":\"a.txt\"}", "written", false);
            return Task.FromResult("ok");
        });

        await Runner(agent).RunPlanAsync(plan.Id, default);

        string contextId = Plans.Get(plan.Id)!.ContextId!;
        string stepTask = FleetPlanContext.StepTaskId(plan.Id, 1);
        Assert.Contains(Store.AllEvents(contextId), e => e.Kind == FleetContextEventKind.Route && e.TaskId == stepTask);
        Assert.Contains(Store.AllEvents(contextId), e => e.Kind == FleetContextEventKind.ToolCall && e.TaskId == stepTask);
    }

    [Fact]
    public async Task A_step_that_passes_its_check_but_never_created_its_file_is_not_done_and_is_retried()
    {
        PlanRecord plan = Approved(Plans, Step("Write the tests", "a.txt"));
        int calls = 0;
        var agent = new FakeStepAgent((prompt, _, _) =>
        {
            // The first two attempts claim success without creating anything (a check like `node --test` passes with no tests).
            if (++calls == 3)
            {
                File.WriteAllText(File1, "finally written");
            }

            return Task.FromResult("Done, all good.");
        });

        await Runner(agent).RunPlanAsync(plan.Id, default);

        PlanRecord after = Plans.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(3, agent.Calls.Count);
        Assert.Contains("do not exist: a.txt", agent.Calls[1].Prompt);
    }

    [Fact]
    public async Task A_step_that_never_creates_its_file_blocks_the_plan_and_says_which_file()
    {
        PlanRecord plan = Approved(Plans, Step("Write the tests", "a.txt"));

        await Runner(new FakeStepAgent((_, _, _) => Task.FromResult("Done."))).RunPlanAsync(plan.Id, default);

        PlanRecord after = Plans.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Contains("a.txt", Store.EventsOfKinds(after.ContextId!, [FleetContextEventKind.Verification], 10).Last().Payload.GetProperty("output").GetString());
    }

    [Fact]
    public async Task A_failing_step_is_told_about_scratch_files_it_left_behind_that_the_plan_does_not_name()
    {
        PlanRecord plan = Approved(Plans, Step("Write the tests", "a.txt"));
        int checks = 0;
        var tools = new PlanTools(Plans, Valid, (command, _, _) =>
            Task.FromResult(command.StartsWith("git ", StringComparison.Ordinal) || ++checks > 1 ? "Exit code: 0\n--- stdout ---\nok" : "Exit code: 1\n--- stdout ---\nunexpected file found"), Journal);
        var agent = new FakeStepAgent((_, _, _) =>
        {
            File.WriteAllText(File1, "the real file");
            File.WriteAllText(Path.Combine(_project, "scratch-experiment.txt"), "left over");
            return Task.FromResult("Done.");
        });
        var runner = new PlanRunnerBuilder(Plans).WithAgent(agent).WithTools(tools)
            .WithRecorder(new PlanContextRecorder(Store, Plans, NullLogger.Instance)).WithJournal(Journal).Build();

        await runner.RunPlanAsync(plan.Id, default);

        // The failing check named the file, and the passing check after it still asks about it: the extra round is the third call.
        Assert.Equal(3, agent.Calls.Count);
        Assert.Contains("scratch-experiment.txt", agent.Calls[1].Prompt);
        Assert.Contains("does not name", agent.Calls[1].Prompt);
        Assert.Contains("were created and are not part of this step: scratch-experiment.txt", agent.Calls[2].Prompt);
        PlanRecord after = Plans.Get(plan.Id)!;
        // The only step is the last one, so its check is the runner's final validation.
        Assert.Contains(after.Events!, e => e.Kind == RunEventKind.FinalValidationFailed && e.Detail.Contains("scratch-experiment.txt"));
        Assert.Contains(after.Events!, e => e.Kind == RunEventKind.StepDone && e.Detail.Contains("scratch-experiment.txt"));
        Assert.True(File.Exists(Path.Combine(_project, "scratch-experiment.txt")), "the fleet reports leftovers, it never deletes them");
    }

    [Fact]
    public async Task A_file_named_by_any_step_of_the_plan_is_not_a_scratch_file()
    {
        PlanRecord plan = Approved(Plans, Step("Write a", "a.txt"), Step("Write b", "b.txt"));
        var agent = new FakeStepAgent((prompt, _, _) =>
        {
            // Step one also writes step two's file early: named by the plan, so not a stray.
            File.WriteAllText(File1, "a");
            File.WriteAllText(Path.Combine(_project, "b.txt"), "b");
            return Task.FromResult("ok");
        });

        await Runner(agent).RunPlanAsync(plan.Id, default);

        Assert.DoesNotContain(Plans.Get(plan.Id)!.Events!, e => e.Kind == RunEventKind.StepDone && e.Detail.Contains("does not name"));
    }

    [Fact]
    public async Task A_step_that_names_a_folder_passes_once_the_folder_exists_and_its_files_are_not_scratch_files()
    {
        // Measured on a real fleet: a step naming "test/" was failed three times after its check passed, because the
        // folder was looked for as a file, and the plan blocked overnight.
        PlanRecord plan = Approved(Plans, Step("Write the tests", "test/"));
        var agent = new FakeStepAgent((_, _, _) =>
        {
            Directory.CreateDirectory(Path.Combine(_project, "test"));
            File.WriteAllText(Path.Combine(_project, "test", "slug.test.js"), "test");
            return Task.FromResult("Done.");
        });

        // Git sees the test the model wrote: a step that names test files is only done when one of them changed.
        await Runner(agent, gitSeesFiles: true).RunPlanAsync(plan.Id, default);

        PlanRecord after = Plans.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Single(agent.Calls);
        Assert.DoesNotContain(after.Events!, e => e.Kind == RunEventKind.StepDone && e.Detail.Contains("does not name"));
    }

    [Fact]
    public async Task A_step_that_names_a_pattern_its_files_already_match_passes_on_its_check()
    {
        // Measured: "Run all tests" named test/*.test.ts, the fleet looked for a file called "*.test.ts", and a check that
        // passed all 22 tests failed three times and blocked the plan.
        Directory.CreateDirectory(Path.Combine(_project, "test"));
        File.WriteAllText(Path.Combine(_project, "test", "app.test.ts"), "test");
        // The step that runs the suite is the last step of a plan with another before it: a step that only runs the tests is
        // not asked to change them.
        PlanRecord plan = Approved(Plans, Step("Prepare", "a.txt"), Step("Run all tests", "test/*.test.ts"));
        var agent = new FakeStepAgent((prompt, _, _) =>
        {
            if (prompt.Contains("(1 of 2)"))
            {
                File.WriteAllText(File1, "prepared");
            }

            return Task.FromResult("All 22 tests passed.");
        });

        await Runner(agent).RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Plans.Get(plan.Id)!.Status);
        Assert.Equal(2, agent.Calls.Count);
    }

    [Fact]
    public async Task A_pattern_nothing_matches_yet_needs_a_matching_file_and_names_the_files_it_matches()
    {
        PlanRecord plan = Approved(Plans, Step("Write the tests", "test/**/*.test.ts"));
        int calls = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            // The first attempt writes nothing; the second writes a test in a sub-folder.
            if (++calls == 2)
            {
                Directory.CreateDirectory(Path.Combine(_project, "test", "server"));
                File.WriteAllText(Path.Combine(_project, "test", "server", "slug.test.ts"), "test");
            }

            return Task.FromResult("Done.");
        });

        await Runner(agent, gitSeesFiles: true).RunPlanAsync(plan.Id, default);

        PlanRecord after = Plans.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(2, agent.Calls.Count);
        Assert.Contains(after.Events!, e => e.Kind == RunEventKind.FinalValidationFailed && e.Detail.Contains("*.test.ts"));
        Assert.DoesNotContain(after.Events!, e => e.Kind == RunEventKind.StepDone && e.Detail.Contains("does not name"));
    }

    [Fact]
    public void A_pattern_names_the_files_it_matches_and_a_single_star_stays_in_its_folder()
    {
        string tests = Path.Combine(_project, "test");
        Assert.True(FleetPlanContext.Names(Path.Combine(tests, "*.test.ts"), Path.Combine(tests, "app.test.ts")));
        Assert.False(FleetPlanContext.Names(Path.Combine(tests, "*.test.ts"), Path.Combine(tests, "server", "app.test.ts")));
        Assert.True(FleetPlanContext.Names(Path.Combine(tests, "**", "*.test.ts"), Path.Combine(tests, "app.test.ts")));
        Assert.True(FleetPlanContext.Names(Path.Combine(tests, "**", "*.test.ts"), Path.Combine(tests, "server", "app.test.ts")));
        Assert.False(FleetPlanContext.Names(Path.Combine(tests, "*.test.ts"), Path.Combine(tests, "app.ts")));
        Assert.True(FleetPlanContext.Names(tests, Path.Combine(tests, "app.test.ts")));
        Assert.False(FleetPlanContext.Names(Path.Combine(_project, "a.txt"), Path.Combine(_project, "a.txt.bak")));
    }

    [Fact]
    public async Task A_check_that_never_finishes_and_cannot_be_healed_blocks_the_plan_before_any_attempt_and_says_why()
    {
        File.WriteAllText(Path.Combine(_project, "package.json"), """{ "scripts": { "dev": "tsx watch src/index.ts" } }""");
        PlanRecord plan = Plans.Approve(Plans.Create(new PlanDraft("Run it", "Run the project", _project, [], [], [], null, null,
            [new PlanStepInput("Start the development server", "npm run dev", ["src/index.ts"], "npm run dev", "standard")])).Id, autoRetries: 0)!;
        var agent = new FakeStepAgent((_, _, _) => Task.FromResult("Started."));

        await Runner(agent).RunPlanAsync(plan.Id, default);

        PlanRecord after = Plans.Get(plan.Id)!;
        Assert.Empty(agent.Calls);
        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Equal(0, after.Steps[0].Attempts);
        PlanRunEvent blocked = Assert.Single(after.Events!, e => e.Kind == RunEventKind.PlanBlocked);
        Assert.Contains("does not exit on its own", blocked.Detail);
        Assert.Contains("skip the step", blocked.Detail);
        Assert.Contains("proposed no replacement", blocked.Detail);
    }

    [Fact]
    public async Task A_skipped_step_counts_as_done_and_the_plan_goes_on_with_the_next_one()
    {
        PlanRecord plan = Approved(Plans, Step("Write a", "a.txt"), Step("Write b", "b.txt"));
        Plans.Update(plan.Id, current => current with { Status = PlanStatus.Blocked });

        Assert.Equal(PlanStatus.Blocked, Plans.SkipStep(plan.Id, 1)!.Status);
        PlanRecord resumed = Plans.Approve(plan.Id, autoRetries: 0)!;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            File.WriteAllText(Path.Combine(_project, "b.txt"), "b");
            return Task.FromResult("Wrote b.");
        });
        await Runner(agent).RunPlanAsync(resumed.Id, default);

        PlanRecord after = Plans.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Contains("(2 of 2)", Assert.Single(agent.Calls).Prompt);
        Assert.StartsWith("Skipped by the user", after.Steps[0].Note);
        Assert.Contains(after.Events!, e => e.Kind == RunEventKind.StepSkipped && e.StepId == 1);
    }

    [Fact]
    public async Task A_step_retried_after_its_plan_blocked_is_told_what_went_wrong_and_starts_its_attempts_again()
    {
        // Measured: after "retry" on a blocked plan, the step's first attempt had nothing of the failure in its prompt,
        // and its attempt count went on from three ("4 of 3").
        PlanRecord plan = Approved(Plans, Step("Write the slug helper", "a.txt"));
        bool fixedNow = false;
        var tools = new PlanTools(Plans, Valid, (command, _, _) => Task.FromResult(
            command.StartsWith("git ", StringComparison.Ordinal) || fixedNow
                ? "Exit code: 0\n--- stdout ---\nok"
                : "Exit code: 1\n--- stdout ---\nnot ok 1 - slug keeps accents"), Journal);
        var agent = new FakeStepAgent((_, _, _) =>
        {
            File.WriteAllText(File1, "slug");
            return Task.FromResult("Done.");
        });
        PlanRunner Runner() => new PlanRunnerBuilder(Plans).WithAgent(agent).WithTools(tools)
            .WithRecorder(new PlanContextRecorder(Store, Plans, NullLogger.Instance)).WithJournal(Journal).Build();

        await Runner().RunPlanAsync(plan.Id, default);
        Assert.Equal(PlanStatus.Blocked, Plans.Get(plan.Id)!.Status);
        // Two conversations: the first one's second round changed no file and brought the same failure back, so the second one
        // (a fresh start with a brief) got the step; on the last rung a round that changes nothing is spent like any other, so it
        // had its three rounds, and each brought the same failure back with no file changed.
        Assert.Equal(2, Plans.Get(plan.Id)!.Steps[0].Attempts);
        Assert.Equal(5, agent.Calls.Count);

        fixedNow = true;
        Plans.Approve(plan.Id, autoRetries: 0);
        await Runner().RunPlanAsync(plan.Id, default);

        string resumed = agent.Calls[5].Prompt;
        Assert.Contains("tried before and did not pass", resumed);
        Assert.Contains("slug keeps accents", resumed);
        PlanRecord after = Plans.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(1, after.Steps[0].Attempts);
        Assert.Contains(after.Events!, e => e.Kind == RunEventKind.RetryApproved);
    }

    [Fact]
    public async Task A_skipped_step_hands_over_to_the_next_one_and_says_its_check_never_ran()
    {
        PlanRecord plan = Approved(Plans, Step("Write a", "a.txt"), Step("Write b", "b.txt"));
        Plans.Update(plan.Id, current => current with { Status = PlanStatus.Blocked });
        PlanRunner runner = Runner(new FakeStepAgent((_, _, _) => Task.FromResult("ok")));

        runner.SkipStep(plan.Id, 1);

        string contextId = Plans.Get(plan.Id)!.ContextId!;
        HandoffEnvelope handoff = Store.LatestHandoff(contextId, FleetPlanContext.StepTaskId(plan.Id, 2))!.Envelope;
        Assert.Equal(FleetPlanContext.StepTaskId(plan.Id, 2), handoff.TaskId);
        Assert.StartsWith("Do step 2", handoff.NextAction);
        Assert.Contains("skipped by the user and its check was NOT run", Assert.Single(handoff.VerificationEvidence));
        Assert.Contains(handoff.CompletedWork, line => line.Contains("Skipped by the user"));
    }

    [Fact]
    public void Only_a_stopped_or_blocked_plan_can_skip_a_step()
    {
        PlanRecord plan = Approved(Plans, Step("Write a", "a.txt"));

        Assert.Equal(StepStatus.Pending, Plans.SkipStep(plan.Id, 1)!.Steps[0].Status);
        Assert.Null(Plans.SkipStep(plan.Id, 9));
    }

    [Fact]
    public async Task A_file_that_already_existed_is_not_required_to_be_created_so_a_removal_step_can_pass()
    {
        File.WriteAllText(File1, "old");
        PlanRecord plan = Approved(Plans, Step("Remove the old file", "a.txt"));

        await Runner(new FakeStepAgent((_, _, _) =>
        {
            File.Delete(File1);
            return Task.FromResult("Removed.");
        })).RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Plans.Get(plan.Id)!.Status);
    }

    [Fact]
    public async Task A_blocked_plan_leaves_the_error_and_a_checkpoint_in_the_record()
    {
        PlanRecord plan = Approved(Plans, Step("Never passes", "a.txt"));
        var tools = new PlanTools(Plans, Valid, (_, _, _) => Task.FromResult("Exit code: 1\n--- stdout ---\nboom"), Journal);
        var runner = new PlanRunnerBuilder(Plans).WithAgent(new FakeStepAgent((_, _, _) => Task.FromResult("ok"))).WithTools(tools)
            .WithRecorder(new PlanContextRecorder(Store, Plans, NullLogger.Instance)).WithJournal(Journal).Build();

        await runner.RunPlanAsync(plan.Id, default);

        string contextId = Plans.Get(plan.Id)!.ContextId!;
        Assert.Equal(PlanStatus.Blocked, Plans.Get(plan.Id)!.Status);
        Assert.Contains(Store.EventsOfKinds(contextId, [FleetContextEventKind.Error], 10), e => ContextText.String(e.Payload, "message")!.Contains("did not pass"));
        // Every round's check is in the record: the worker's three rounds, then the fresh conversation's three.
        Assert.Equal(2 * RepairLadder.DefaultRoundsPerRung, Store.EventsOfKinds(contextId, [FleetContextEventKind.Verification], 10).Count);
        Assert.Equal("plan-blocked", Store.LatestCheckpoint(contextId)!.Kind);
    }
}
