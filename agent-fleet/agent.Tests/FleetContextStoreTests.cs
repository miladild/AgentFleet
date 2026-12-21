using System.Text.Json;

namespace AgentFleet.Tests;

public sealed class FleetContextStoreTests : ContextTestBase
{
    [Fact]
    public void The_same_transcript_saved_twice_is_journaled_once()
    {
        string id = NewContextId();
        JsonElement messages = Messages(("m1", "user", "add a cache"), ("m2", "assistant", "done"));

        Store.UpsertMessages(id, "Cache", messages);
        Store.UpsertMessages(id, "Cache", messages);

        IReadOnlyList<FleetContextEvent> events = Store.AllEvents(id).Where(e => e.Kind == FleetContextEventKind.Message).ToList();
        Assert.Equal(2, events.Count);
        Assert.Equal(2, Store.GetContext(id)!.MessageCount);
    }

    [Fact]
    public void A_huge_attachment_is_shortened_in_the_event_but_kept_whole_in_the_resumable_transcript()
    {
        string id = NewContextId();
        string image = "[[FLEET_IMAGE:image/png:" + new string('A', 300_000) + "]]";

        Store.UpsertMessages(id, "Screenshot", Messages(("m1", "user", "look at this " + image)));

        FleetContextEvent recorded = Assert.Single(Store.AllEvents(id), e => e.Kind == FleetContextEventKind.Message);
        Assert.True(recorded.Payload.GetRawText().Length < 25_000);
        Assert.Contains("left out of the record", recorded.Payload.GetRawText());
        Assert.Contains(image, Store.GetSessionRecord(id)!.Messages.GetRawText());
    }

    [Fact]
    public void Only_the_newest_version_of_a_file_counts_as_the_files_state_and_older_versions_are_history_not_drift()
    {
        string id = NewContextId();
        string file = Path.Combine(Root, "notes.txt");
        File.WriteAllText(file, "first draft");
        Store.RecordArtifact(id, "t1", file);
        File.WriteAllText(file, "second draft, longer");
        Store.RecordArtifact(id, "t2", file);

        Assert.Equal(2, Store.ListArtifacts(id).Count);
        FleetArtifact latest = Assert.Single(Store.LatestArtifacts(id));
        Assert.Equal(2, latest.Version);
        Assert.True(latest.MatchesRecordedHash);
        Assert.Empty(Store.RecordArtifactDivergences(id));
        Assert.Single(Store.VerifyArtifacts(id));
    }

    [Fact]
    public void The_latest_files_are_the_newest_version_of_each_in_path_order_and_can_be_cut_to_the_first_few()
    {
        string id = NewContextId();
        string second = Path.Combine(Root, "b.txt");
        string first = Path.Combine(Root, "a.txt");
        foreach (string file in new[] { second, first })
        {
            File.WriteAllText(file, "one");
            Store.RecordArtifact(id, "t1", file);
            File.WriteAllText(file, "two, longer");
            Store.RecordArtifact(id, "t2", file);
        }

        IReadOnlyList<FleetArtifact> latest = Store.LatestArtifacts(id);
        Assert.Equal([first, second], latest.Select(artifact => artifact.Path));
        Assert.All(latest, artifact => Assert.Equal((2, true), (artifact.Version, artifact.MatchesRecordedHash)));
        Assert.Equal(first, Assert.Single(Store.LatestArtifacts(id, maxFiles: 1)).Path);
        Assert.Equal(4, Store.ListArtifacts(id).Count);
    }

    [Fact]
    public void A_file_rewritten_with_the_same_length_a_moment_later_is_still_noticed()
    {
        string id = NewContextId();
        string file = Path.Combine(Root, "same-length.txt");
        File.WriteAllText(file, "aaaa");
        Store.RecordArtifact(id, "t1", file);
        Store.LatestArtifacts(id);

        File.WriteAllText(file, "bbbb");

        FleetArtifact latest = Assert.Single(Store.LatestArtifacts(id));
        Assert.False(latest.MatchesRecordedHash);
        Assert.Single(Store.RecordArtifactDivergences(id));
    }

    [Fact]
    public void A_large_file_is_hashed_from_a_stream_and_a_locked_file_is_not_called_changed()
    {
        string id = NewContextId();
        string big = Path.Combine(Root, "big.bin");
        using (var stream = File.Create(big))
        {
            stream.SetLength(40L * 1024 * 1024);
        }

        FleetArtifact recorded = Store.RecordArtifact(id, "t1", big);

        Assert.Equal(40L * 1024 * 1024, recorded.Length);
        Assert.Equal(64, recorded.Sha256!.Length);

        // Another program holds the file open with no sharing: it cannot be read, but that is not a change.
        using var held = new FileStream(big, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.True(Assert.Single(Store.LatestArtifacts(id)).MatchesRecordedHash);
    }

    [Fact]
    public void An_edited_message_becomes_an_update_event_and_nothing_is_lost()
    {
        string id = NewContextId();
        Store.UpsertMessages(id, "t", Messages(("m1", "user", "first wording")));

        Store.UpsertMessages(id, "t", Messages(("m1", "user", "second wording")));

        IReadOnlyList<FleetContextEvent> kinds = Store.AllEvents(id);
        Assert.Contains(kinds, e => e.Kind == FleetContextEventKind.Message);
        Assert.Contains(kinds, e => e.Kind == FleetContextEventKind.MessageUpdated);
    }

    [Fact]
    public void An_id_that_is_not_a_hyphenated_guid_is_refused()
    {
        Assert.False(FleetRequestContext.IsValidContextId(Guid.NewGuid().ToString("N")));
        Assert.False(FleetRequestContext.IsValidContextId("not-a-guid"));
        Assert.True(FleetRequestContext.IsValidContextId(NewContextId()));
        Assert.Throws<ArgumentException>(() => Store.EnsureContext(Guid.NewGuid().ToString("N")));
    }

    [Fact]
    public void Everything_survives_the_backend_restarting()
    {
        string id = NewContextId();
        Store.UpsertMessages(id, "Long job", Messages(("m1", "user", "migrate the database")));
        using (Scope(id))
        {
            Journal.RecordDecision("Use PostgreSQL, not SQLite", "the user needs concurrent writers");
        }

        Store.SaveHandoff(new HandoffEnvelope(1, id, "task-2", "step 1", "step 2", DateTimeOffset.UtcNow, "goal", "current", [], [], [], [], [], [], [], "do it", "done", []));
        Store.SaveCheckpoint(id, null, "test", new { note = "before restart" });

        Restart();

        Assert.Equal("Long job", Store.GetContext(id)!.Title);
        Assert.Contains(Store.EventsOfKinds(id, [FleetContextEventKind.Decision], 10, pinnedOnly: true), e => ContextText.String(e.Payload, "text")!.Contains("PostgreSQL"));
        Assert.NotNull(Store.LatestHandoff(id, "task-2"));
        Assert.Equal("before restart", ContextText.String(Store.LatestCheckpoint(id)!.State, "note"));
    }

    [Fact]
    public void An_old_json_session_is_imported_once_and_never_overwrites_a_chat_continued_since()
    {
        string sessions = Path.Combine(Root, "sessions");
        Directory.CreateDirectory(sessions);
        string id = NewContextId();
        File.WriteAllText(Path.Combine(sessions, id + ".json"),
            JsonSerializer.Serialize(new { id, title = "Old chat", createdUtc = DateTimeOffset.UtcNow, updatedUtc = DateTimeOffset.UtcNow, messages = new[] { new { id = "a", role = "user", content = "hello" } } }));

        Restart();
        Assert.Equal("Old chat", Store.GetContext(id)!.Title);
        Store.UpsertMessages(id, "Old chat", Messages(("a", "user", "hello"), ("b", "assistant", "hi"), ("c", "user", "and more")));

        Restart();

        Assert.Equal(3, Store.GetContext(id)!.MessageCount);
    }

    [Fact]
    public void Sessions_list_only_chats_that_have_messages()
    {
        string chat = NewContextId();
        string plan = NewContextId();
        Store.UpsertMessages(chat, "A chat", Messages(("m", "user", "hi")));
        Store.EnsureContext(plan, "Plan: something");

        Assert.Equal([chat], Store.ListSessions().Select(s => s.Id));
        Assert.Equal(2, Store.ListContexts().Count);
    }

    [Fact]
    public void Tool_calls_and_results_are_recorded_with_what_was_asked_and_what_came_back()
    {
        string id = NewContextId();
        using (Scope(id))
        {
            Journal.RecordToolExecution("call-1", "read_file", "{\"path\":\"C:\\\\p\\\\a.cs\"}", "class A {}", isError: false);
        }

        IReadOnlyList<FleetContextEvent> events = Store.AllEvents(id);
        FleetContextEvent call = Assert.Single(events, e => e.Kind == FleetContextEventKind.ToolCall);
        FleetContextEvent result = Assert.Single(events, e => e.Kind == FleetContextEventKind.ToolResult);
        Assert.Equal("read_file", ContextText.String(call.Payload, "name"));
        Assert.Contains("a.cs", ContextText.String(call.Payload, "arguments"));
        Assert.Equal("call-1", ContextText.String(result.Payload, "callId"));
        Assert.Equal(64, ContextText.String(result.Payload, "sha256")!.Length);
        Assert.False(ContextText.Bool(result.Payload, "isError"));
    }

    [Fact]
    public void Nothing_is_written_when_no_context_is_in_scope()
    {
        Journal.RecordToolExecution("c", "read_file", "{}", "x", false);
        Journal.RecordRoute("worker1", "standard", "Off", "routed");
        Assert.Null(Journal.RecordDecision("nobody will hear this", null));
        Assert.Null(Injected("worker1"));
        Assert.Empty(Store.ListContexts());
    }
}
