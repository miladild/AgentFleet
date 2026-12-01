using Microsoft.Extensions.AI;

namespace AgentFleet.Tests;

public sealed class ContextContinuityTests : ContextTestBase
{

    [Fact]
    public void A_pinned_decision_is_recalled_when_the_work_moves_heavy_then_light_then_heavy()
    {
        string id = NewContextId();
        using (Scope(id))
        {
            Journal.RecordDecision("The public API stays backwards compatible", "other teams depend on it", "constraint");
            Journal.RecordDecision("Use the token bucket algorithm for rate limiting", null);
        }

        foreach (string node in new[] { "hub", "worker1", "hub" })
        {
            using (Scope(id))
            {
                string? injection = Journal.BuildInjection(node);
                Assert.NotNull(injection);
                Assert.Contains("token bucket", injection);
                Assert.Contains("backwards compatible", injection);
                Assert.Contains("[constraint, noted by the assistant]", injection);
            }
        }
    }

    [Fact]
    public void What_each_agent_was_handed_is_recorded_so_it_can_be_inspected()
    {
        string id = NewContextId();
        long pinned;
        using (Scope(id))
        {
            pinned = Journal.RecordDecision("Use tabs, not spaces", null)!.Value;
            Journal.BuildInjection("hub");
            Journal.BuildInjection("worker1");
        }

        IReadOnlyList<FleetContextEvent> deliveries = Store.EventsOfKinds(id, [FleetContextEventKind.ContextAssembled], 10);
        Assert.Equal(["hub", "worker1"], deliveries.Select(e => e.Node));
        Assert.All(deliveries, e => Assert.Contains("Use tabs", ContextText.String(e.Payload, "text")));
        Assert.All(deliveries, e => Assert.Contains(pinned, e.Payload.GetProperty("eventIds").EnumerateArray().Select(x => x.GetInt64())));
    }

    [Fact]
    public void The_same_block_sent_again_in_a_tool_loop_is_not_recorded_again()
    {
        string id = NewContextId();
        using (Scope(id))
        {
            Journal.RecordDecision("One fact", null);
            Journal.BuildInjection("hub");
            Journal.BuildInjection("hub");
            Journal.BuildInjection("hub");
        }

        Assert.Single(Store.EventsOfKinds(id, [FleetContextEventKind.ContextAssembled], 10));
    }

    [Fact]
    public void A_pinned_decision_says_who_pinned_it_so_a_model_noted_one_is_not_mistaken_for_the_users()
    {
        string id = NewContextId();
        using (Scope(id))
        {
            Journal.RecordDecision("Use tabs", null);
        }

        Store.AppendEvent(id, FleetContextEventKind.Decision, new { text = "Never touch the billing module", category = "constraint" }, new FleetEventAttribution(Actor: "user", Pinned: true));

        string text = ContextAssembler.Assemble(Store, new ContextAssemblyRequest(id)).Text;

        Assert.Contains("[decision, noted by the assistant] Use tabs", text);
        Assert.Contains("[constraint, from the user] Never touch the billing module", text);
    }

    [Fact]
    public void An_unpinned_decision_stops_being_sent_but_stays_in_the_record()
    {
        string id = NewContextId();
        long? pinned;
        using (Scope(id))
        {
            pinned = Journal.RecordDecision("Temporary rule", null);
        }

        Assert.True(Store.PinEvent(id, pinned!.Value, false));

        Assert.DoesNotContain("Temporary rule", ContextAssembler.Assemble(Store, new ContextAssemblyRequest(id)).Text);
        Assert.NotNull(Store.GetEvent(id, pinned.Value));
    }

    [Fact]
    public void A_context_with_nothing_worth_sending_adds_no_message_and_no_cost()
    {
        string id = NewContextId();
        Store.UpsertMessages(id, "chat", Messages(("m", "user", "hello")));
        using (Scope(id))
        {
            Assert.Null(Journal.BuildInjection("hub"));
        }
    }

    [Fact]
    public void The_context_goes_after_the_leading_system_messages_and_before_the_conversation()
    {
        List<ChatMessage> messages =
        [
            new(ChatRole.System, "rules"),
            new(ChatRole.System, "more rules"),
            new(ChatRole.User, "hello")
        ];

        IReadOnlyList<ChatMessage> result = ContextInjection.Apply(messages, "DURABLE");

        Assert.Equal(["rules", "more rules", "DURABLE", "hello"], result.Select(m => m.Text));
        Assert.Same(messages, ContextInjection.Apply(messages, null));
    }

    [Fact]
    public void A_step_is_told_about_its_own_failed_checks_not_the_ones_earlier_steps_already_got_past()
    {
        string id = NewContextId();
        Store.AppendEvent(id, FleetContextEventKind.Verification, new { command = "check one", passed = false, output = "old failure of step one" }, new FleetEventAttribution("task-1"));
        Store.AppendEvent(id, FleetContextEventKind.Verification, new { command = "check two", passed = false, output = "failure of step two" }, new FleetEventAttribution("task-2"));

        string forTwo = ContextAssembler.Assemble(Store, new ContextAssemblyRequest(id, "task-2")).Text;
        string forChat = ContextAssembler.Assemble(Store, new ContextAssemblyRequest(id)).Text;

        Assert.Contains("failure of step two", forTwo);
        Assert.DoesNotContain("old failure of step one", forTwo);
        Assert.Contains("old failure of step one", forChat);
    }

    [Fact]
    public void Pinned_facts_are_never_cut_even_when_the_budget_is_tiny()
    {
        string id = NewContextId();
        using (Scope(id))
        {
            Journal.RecordDecision("Never delete the audit table", null, "constraint");
        }

        for (int i = 0; i < 10; i++)
        {
            Store.AppendEvent(id, FleetContextEventKind.Verification, new { command = "dotnet test", passed = false, output = new string('x', 500) });
        }

        ContextAssemblyPreview preview = ContextAssembler.Assemble(Store, new ContextAssemblyRequest(id, MaxCharacters: 700));

        Assert.Contains("Never delete the audit table", preview.Text);
        Assert.True(preview.WasTruncated);
    }

    [Fact]
    public void Compaction_keeps_the_goal_the_pending_request_and_tool_provenance_and_deletes_nothing()
    {
        string id = NewContextId();
        var conversation = new List<(string, string, string)>();
        for (int i = 0; i < 12; i++)
        {
            conversation.Add(($"u{i}", "user", i == 0 ? "Build a billing export for finance" : $"request number {i}"));
            conversation.Add(($"a{i}", "assistant", $"answer {i}"));
        }

        using (Scope(id))
        {
            Journal.RecordDecision("Exports are CSV, UTF-8", null);
            for (int i = 0; i < 8; i++)
            {
                Journal.RecordToolExecution($"c{i}", "read_file", $"{{\"path\":\"src/file{i}.cs\"}}", "content " + i, false);
            }
        }

        Store.UpsertMessages(id, "Billing", Messages(conversation.ToArray()));
        int before = Store.AllEvents(id).Count;

        FleetContextSummaryRecord? summary = ContextCompactor.Compact(Store, id, keepRecentMessages: 4, minimumEvents: 5);

        Assert.NotNull(summary);
        Assert.Contains("Build a billing export for finance", summary.Text);
        Assert.Contains("read_file", summary.Text);
        Assert.Contains("file3.cs", summary.Text);
        Assert.True(Store.AllEvents(id).Count >= before, "compaction adds a record, it never removes one");
        Assert.NotEmpty(summary.SourceEventIds);

        ContextAssemblyPreview preview = ContextAssembler.Assemble(Store, new ContextAssemblyRequest(id));
        Assert.Contains("Exports are CSV", preview.Text);
        Assert.Contains("Earlier work, summarised", preview.Text);
    }

    [Fact]
    public void Searching_the_record_finds_earlier_tool_output_and_hides_the_fleets_own_context_blocks()
    {
        string id = NewContextId();
        using (Scope(id))
        {
            Journal.RecordDecision("Retry three times", null);
            Journal.BuildInjection("hub");
            Journal.RecordToolExecution("c1", "run_command", "{\"command\":\"dotnet test\"}", "Failed: LoginTests.Rejects_the_sixth_attempt", true);
            var tools = new ContextTools(Journal);

            string found = tools.SearchContext("sixth_attempt");
            string none = tools.SearchContext("nothing like this");

            Assert.Contains("run_command", found);
            Assert.DoesNotContain("context-assembled", found);
            Assert.Contains("Nothing in this conversation's record", none);
        }
    }

    [Fact]
    public void The_same_decision_pinned_again_is_not_added_twice_even_when_worded_with_different_spacing_and_punctuation()
    {
        string id = NewContextId();
        using (Scope(id))
        {
            long? first = Journal.RecordDecision("Use the token bucket algorithm.", null);
            long? again = Journal.RecordDecision("  use the TOKEN bucket   algorithm ", "a different reason");
            long? other = Journal.RecordDecision("Refill once a second", null);

            Assert.Equal(first, again);
            Assert.NotEqual(first, other);
        }

        Assert.Equal(2, Store.EventsOfKinds(id, [FleetContextEventKind.Decision], 10, pinnedOnly: true).Count);
    }

    [Fact]
    public void The_decision_tool_pins_and_says_so_and_refuses_without_a_context()
    {
        var tools = new ContextTools(Journal);
        Assert.Contains("nothing was saved", tools.RecordDecision("x"));

        string id = NewContextId();
        using (Scope(id))
        {
            string reply = tools.RecordDecision("Store money as integer cents", "avoids rounding", "constraint");
            Assert.Contains("Pinned as #", reply);
            Assert.Contains("(constraint)", reply);
            Assert.StartsWith("Error", tools.RecordDecision("  "));
        }
    }
}
