using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

public sealed class ContextMiddlewareTests : ContextTestBase
{
    private async Task<(HttpResponseMessage Response, FleetRequestIdentity? Seen, string Body)> Post(string json)
    {
        FleetRequestIdentity? seen = null;
        string body = string.Empty;
        using IHost host = await new HostBuilder()
            .ConfigureWebHost(web => web
                .UseTestServer()
                .Configure(app =>
                {
                    FleetContextMiddleware.Use(app, Store, RequestContext, NullLogger.Instance);
                    app.Run(async context =>
                    {
                        seen = RequestContext.Current;
                        body = await new StreamReader(context.Request.Body).ReadToEndAsync();
                        await context.Response.WriteAsync("ok");
                    });
                }))
            .StartAsync();

        HttpResponseMessage response = await host.GetTestClient().PostAsync("/", new StringContent(json, System.Text.Encoding.UTF8, "application/json"));
        return (response, seen, body);
    }

    [Fact]
    public async Task A_run_joins_its_context_is_journaled_and_the_framework_still_gets_the_body()
    {
        string id = NewContextId();
        string json = JsonSerializer.Serialize(new
        {
            threadId = id,
            runId = "r1",
            forwardedProps = new { fleetSurface = "vscode" },
            messages = new[] { new { id = "m1", role = "user", content = "Refactor the invoice service to be async" } }
        });

        (HttpResponseMessage response, FleetRequestIdentity? seen, string body) = await Post(json);

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(id, seen?.ContextId);
        Assert.Equal("vscode", seen?.Surface);
        Assert.Equal(json, body);
        FleetContextSummary context = Store.GetContext(id)!;
        Assert.StartsWith("Refactor the invoice service", context.Title);
        Assert.Equal(1, context.MessageCount);
        Assert.Contains(Store.AllEvents(id), e => e.Kind == FleetContextEventKind.RunInput);
    }

    [Fact]
    public async Task A_second_run_of_the_same_chat_does_not_duplicate_the_messages_or_rename_it()
    {
        string id = NewContextId();
        string first = JsonSerializer.Serialize(new { threadId = id, runId = "r1", messages = new[] { new { id = "m1", role = "user", content = "Original question" } } });
        string second = JsonSerializer.Serialize(new
        {
            threadId = id,
            runId = "r2",
            messages = new object[]
            {
                new { id = "m1", role = "user", content = "Original question" },
                new { id = "m2", role = "assistant", content = "An answer" },
                new { id = "m3", role = "user", content = "A follow-up" }
            }
        });

        await Post(first);
        await Post(second);

        Assert.Equal(3, Store.AllEvents(id).Count(e => e.Kind == FleetContextEventKind.Message));
        Assert.StartsWith("Original question", Store.GetContext(id)!.Title);
    }

    [Fact]
    public async Task A_surface_that_joins_a_chat_is_journaled_without_taking_over_its_transcript()
    {
        // A web chat, then VS Code's model picker linked to it: the picker sends its own transcript.
        string id = NewContextId();
        Store.UpsertMessages(id, "Rate limiter design", Messages(("w1", "user", "Design a rate limiter"), ("w2", "assistant", "Use a token bucket")), "ag-ui");
        string picker = JsonSerializer.Serialize(new
        {
            threadId = id,
            runId = "p1",
            forwardedProps = new { fleetSurface = "vscode-model", fleetTranscript = "journal" },
            messages = new[] { new { id = "vp-aaa", role = "user", content = "Now add tests for it" } }
        });

        (_, FleetRequestIdentity? seen, _) = await Post(picker);
        await Post(picker);

        Assert.Equal(id, seen?.ContextId);
        Assert.True(seen?.Joined);
        SessionRecord transcript = Store.GetSessionRecord(id)!;
        Assert.Equal(2, transcript.Messages.GetArrayLength());
        Assert.Equal("Rate limiter design", Store.GetContext(id)!.Title);
        FleetContextEvent joined = Assert.Single(Store.AllEvents(id), e => e.Kind == FleetContextEventKind.Message && e.Payload.GetRawText().Contains("Now add tests"));
        Assert.Contains("vscode-model", joined.Payload.GetRawText());
    }

    [Fact]
    public void A_joined_surface_is_handed_the_latest_turns_and_an_ordinary_client_is_not()
    {
        string id = NewContextId();
        Store.UpsertMessages(id, "t", Messages(
            ("w1", "user", "Design a rate limiter for the login endpoint"),
            ("w2", "assistant", "Use a token bucket, capacity 5, refill 1 per second"),
            ("w3", "system", "internal instructions")), "ag-ui");

        string? ordinary;
        using (RequestContext.Push(new FleetRequestIdentity(id, "r1", "ag-ui")))
        {
            ordinary = Journal.BuildInjection("hub");
        }

        string? joined;
        using (RequestContext.Push(new FleetRequestIdentity(id, "r2", "vscode-model", Joined: true)))
        {
            joined = Journal.BuildInjection("hub");
        }

        Assert.Null(ordinary);
        Assert.NotNull(joined);
        Assert.Contains("assistant: Use a token bucket, capacity 5", joined);
        Assert.Contains("user: Design a rate limiter", joined);
        Assert.DoesNotContain("internal instructions", joined);
    }

    [Theory]
    [InlineData("\"journal\"", true)]
    [InlineData("\"replace\"", false)]
    [InlineData("true", false)]
    public async Task Only_the_exact_journal_flag_keeps_the_transcript(string flag, bool journalOnly)
    {
        string id = NewContextId();
        Store.UpsertMessages(id, "t", Messages(("w1", "user", "first")), "ag-ui");
        string json = $$"""{"threadId":"{{id}}","runId":"r","forwardedProps":{"fleetTranscript":{{flag}}},"messages":[{"id":"x1","role":"user","content":"other"}]}""";

        await Post(json);

        string visible = Store.GetSessionRecord(id)!.Messages.GetRawText();
        Assert.Equal(journalOnly, visible.Contains("first") && !visible.Contains("other"));
    }

    [Fact]
    public async Task A_request_without_a_guid_thread_id_passes_through_with_no_context()
    {
        string json = JsonSerializer.Serialize(new { threadId = "t-123", runId = "r", messages = new[] { new { id = "m", role = "user", content = "hi" } } });

        (HttpResponseMessage response, FleetRequestIdentity? seen, string body) = await Post(json);

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        Assert.Null(seen);
        Assert.Equal(json, body);
        Assert.Empty(Store.ListContexts());
    }

    [Fact]
    public async Task Garbage_bodies_never_break_the_request()
    {
        (HttpResponseMessage response, FleetRequestIdentity? seen, _) = await Post("{ this is not json");

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        Assert.Null(seen);
    }
}
