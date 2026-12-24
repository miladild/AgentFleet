using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

/// <summary>
/// The guard that keeps an Ollama model and a one-model engine off the same graphics card: it reads what the Ollama beside the engine
/// holds, unloads every model that has graphics memory, says no when one will not leave, and leaves a model that runs on the
/// processor alone, and an Ollama that is not running, as they are. Nothing here reaches a real Ollama.
/// </summary>
public sealed class GraphicsCardGuardTests
{
    private static readonly Uri Ollama = new("http://127.0.0.1:11434/");
    private const long Gigabyte = FakeCardOllama.Gigabyte;

    // The engine as the handler meets it: every request that reaches it is recorded.
    private sealed class Recording : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Paths.Add(request.RequestUri!.AbsolutePath);
            return Task.FromResult(TestDoubles.JsonReply("{\"answered\":true}"));
        }
    }

    [Fact]
    public async Task A_card_with_no_model_on_it_is_clear_and_nothing_is_unloaded()
    {
        var ollama = new FakeCardOllama();

        CardVerdict verdict = await ollama.Guard().EnsureClearAsync(Ollama, CancellationToken.None);

        Assert.True(verdict.Clear);
        Assert.Empty(verdict.Unloaded);
        Assert.Empty(ollama.Unloads);
    }

    [Fact]
    public async Task A_model_that_holds_graphics_memory_is_unloaded_with_keep_alive_zero_and_the_card_is_then_clear()
    {
        var ollama = new FakeCardOllama();
        ollama.Loaded.Add(("small-router:latest", 3 * Gigabyte));

        CardVerdict verdict = await ollama.Guard().EnsureClearAsync(Ollama, CancellationToken.None);

        Assert.True(verdict.Clear);
        Assert.Equal(["small-router:latest"], verdict.Unloaded);
        Assert.Equal(["small-router:latest keep_alive 0"], ollama.Unloads);
        Assert.Empty(ollama.Loaded);
    }

    [Fact]
    public async Task A_model_that_runs_on_the_processor_alone_is_left_alone()
    {
        var ollama = new FakeCardOllama();
        ollama.Loaded.Add(("small-router:latest", 0));

        CardVerdict verdict = await ollama.Guard().EnsureClearAsync(Ollama, CancellationToken.None);

        Assert.True(verdict.Clear);
        Assert.Empty(ollama.Unloads);
        Assert.Single(ollama.Loaded);
    }

    [Fact]
    public async Task A_model_that_will_not_leave_the_card_makes_the_answer_no_and_names_the_model_and_its_size()
    {
        var ollama = new FakeCardOllama { WillUnload = false };
        ollama.Loaded.Add(("stuck-model:latest", 6 * Gigabyte));

        CardVerdict verdict = await ollama.Guard().EnsureClearAsync(Ollama, CancellationToken.None);

        Assert.False(verdict.Clear);
        Assert.Contains("stuck-model:latest", verdict.Reason, StringComparison.Ordinal);
        Assert.Contains("6144 MiB", verdict.Reason, StringComparison.Ordinal);
        Assert.Equal(["stuck-model:latest keep_alive 0"], ollama.Unloads);
        Assert.DoesNotContain("127.0.0.1", verdict.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_ollama_that_is_not_running_has_nothing_to_clear()
    {
        var ollama = new FakeCardOllama { Unreachable = true };

        CardVerdict verdict = await ollama.Guard().EnsureClearAsync(Ollama, CancellationToken.None);

        Assert.True(verdict.Clear);
        Assert.Empty(verdict.Unloaded);
    }

    [Fact]
    public async Task An_ollama_that_runs_but_cannot_be_read_is_not_trusted_after_a_second_try()
    {
        var ollama = new FakeCardOllama { ListStatus = HttpStatusCode.InternalServerError };

        CardVerdict verdict = await ollama.Guard().EnsureClearAsync(Ollama, CancellationToken.None);

        Assert.False(verdict.Clear);
        Assert.Contains("did not say which models it holds", verdict.Reason, StringComparison.Ordinal);
        Assert.Equal(2, ollama.Reads);
        Assert.Empty(ollama.Unloads);
    }

    [Fact]
    public async Task An_ollama_on_another_computer_that_cannot_be_read_does_not_shut_its_engine_out()
    {
        // A firewall may drop the call instead of refusing it: nothing can be known of that Ollama from here.
        var ollama = new FakeCardOllama { ListStatus = HttpStatusCode.GatewayTimeout };

        CardVerdict verdict = await ollama.Guard().EnsureClearAsync(new Uri("http://worker-a.example.test:11434/"), CancellationToken.None);

        Assert.True(verdict.Clear);
        Assert.Empty(ollama.Unloads);
    }

    [Fact]
    public async Task An_ollama_on_another_computer_that_did_not_answer_no_longer_holds_requests_up_and_is_cleared_once_it_answers()
    {
        var worker = new Uri("http://worker-a.example.test:11434/");
        var ollama = new FakeCardOllama { TimesOut = true };
        GraphicsCardGuard guard = ollama.Guard();
        await guard.EnsureClearAsync(worker, CancellationToken.None);

        // It is started and takes the card. The next request does not wait for it, but finds out that it answers now.
        ollama.TimesOut = false;
        ollama.Loaded.Add(("small-router:latest", 3 * Gigabyte));
        CardVerdict atOnce = await guard.EnsureClearAsync(worker, CancellationToken.None);
        Assert.True(atOnce.Clear);
        Assert.Empty(ollama.Unloads);

        CardVerdict cleared = await guard.EnsureClearAsync(worker, CancellationToken.None);
        Assert.Equal(["small-router:latest"], cleared.Unloaded);
    }

    [Fact]
    public async Task An_ollama_on_another_computer_that_answers_with_an_error_is_asked_again_before_the_next_request()
    {
        var worker = new Uri("http://worker-a.example.test:11434/");
        var ollama = new FakeCardOllama { ListStatus = HttpStatusCode.InternalServerError };
        var clock = new ManualClock();
        GraphicsCardGuard guard = ollama.Guard(clock);
        await guard.EnsureClearAsync(worker, CancellationToken.None);

        ollama.ListStatus = HttpStatusCode.OK;
        ollama.Loaded.Add(("small-router:latest", 3 * Gigabyte));
        clock.Advance(TimeSpan.FromSeconds(10));

        Assert.Equal(["small-router:latest"], (await guard.EnsureClearAsync(worker, CancellationToken.None)).Unloaded);
    }

    [Fact]
    public async Task An_ollama_on_this_computer_that_does_not_answer_is_never_taken_as_absent()
    {
        var ollama = new FakeCardOllama { TimesOut = true };
        GraphicsCardGuard guard = ollama.Guard();

        Assert.False((await guard.EnsureClearAsync(Ollama, CancellationToken.None)).Clear);
        Assert.False((await guard.EnsureClearAsync(Ollama, CancellationToken.None)).Clear);
    }

    [Fact]
    public async Task An_ollama_that_a_machine_uses_is_asked_before_every_request_even_when_it_did_not_answer()
    {
        var worker = new Uri("http://worker-a.example.test:11434/");
        var ollama = new FakeCardOllama { ListStatus = HttpStatusCode.GatewayTimeout };
        GraphicsCardGuard guard = ollama.Guard();
        Assert.True((await guard.EnsureClearAsync(worker, CancellationToken.None)).Clear);

        Assert.False((await guard.EnsureClearAsync(worker, CancellationToken.None, trustRecent: false, inUse: true)).Clear);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_ollama_that_a_machine_uses_shuts_the_engine_out_only_when_it_accepts_a_connection_and_stays_silent(bool accepts)
    {
        var ollama = new FakeCardOllama { TimesOut = true };
        var guard = new GraphicsCardGuard(() => new HttpClient(ollama, disposeHandler: false), pause: (_, _) => Task.CompletedTask,
            accepts: (_, _) => Task.FromResult(accepts));

        CardVerdict verdict = await guard.EnsureClearAsync(new Uri("http://worker-a.example.test:11434/"), CancellationToken.None, inUse: true);
        CardVerdict here = await guard.EnsureClearAsync(Ollama, CancellationToken.None, inUse: true);

        Assert.Equal(!accepts, verdict.Clear);
        Assert.False(here.Clear);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public async Task An_ollama_on_this_computer_is_asked_only_when_something_listens_on_its_port(bool listening, int reads)
    {
        var ollama = new FakeCardOllama();
        var guard = new GraphicsCardGuard(() => new HttpClient(ollama, disposeHandler: false), isListening: port => port == 11434 && listening);

        Assert.True((await guard.EnsureClearAsync(Ollama, CancellationToken.None)).Clear);
        Assert.Equal(reads, ollama.Reads);
    }

    [Fact]
    public async Task An_ollama_on_another_computer_that_can_be_read_is_cleared_like_any_other()
    {
        var ollama = new FakeCardOllama();
        ollama.Loaded.Add(("small-router:latest", 3 * Gigabyte));

        CardVerdict verdict = await ollama.Guard().EnsureClearAsync(new Uri("http://worker-a.example.test:11434/"), CancellationToken.None);

        Assert.True(verdict.Clear);
        Assert.Equal(["small-router:latest"], verdict.Unloaded);
    }

    [Fact]
    public async Task A_clear_answer_is_kept_for_a_few_seconds_and_then_the_ollama_is_read_again()
    {
        var ollama = new FakeCardOllama();
        var clock = new ManualClock();
        GraphicsCardGuard guard = ollama.Guard(clock);

        await guard.EnsureClearAsync(Ollama, CancellationToken.None);
        await guard.EnsureClearAsync(Ollama, CancellationToken.None);
        Assert.Equal(1, ollama.Reads);

        clock.Advance(GraphicsCardGuard.VerdictLifetime + TimeSpan.FromSeconds(1));
        ollama.Loaded.Add(("late-model:latest", Gigabyte));
        CardVerdict verdict = await guard.EnsureClearAsync(Ollama, CancellationToken.None);

        Assert.True(verdict.Clear);
        Assert.Equal(["late-model:latest"], verdict.Unloaded);
        Assert.True(ollama.Reads >= 2);
    }

    [Fact]
    public async Task A_check_that_does_not_trust_the_recent_answer_reads_the_ollama_again_at_once()
    {
        var ollama = new FakeCardOllama();
        GraphicsCardGuard guard = ollama.Guard(new ManualClock());
        await guard.EnsureClearAsync(Ollama, CancellationToken.None);
        ollama.Loaded.Add(("just-loaded:latest", Gigabyte));

        CardVerdict trusting = await guard.EnsureClearAsync(Ollama, CancellationToken.None);
        CardVerdict reading = await guard.EnsureClearAsync(Ollama, CancellationToken.None, trustRecent: false);

        Assert.Empty(trusting.Unloaded);
        Assert.Equal(["just-loaded:latest"], reading.Unloaded);
    }

    [Fact]
    public async Task A_refusal_is_not_kept_so_the_next_call_looks_again()
    {
        var ollama = new FakeCardOllama { WillUnload = false };
        ollama.Loaded.Add(("stuck-model:latest", Gigabyte));
        GraphicsCardGuard guard = ollama.Guard(new ManualClock());

        CardVerdict first = await guard.EnsureClearAsync(Ollama, CancellationToken.None);
        ollama.Loaded.Clear();
        CardVerdict second = await guard.EnsureClearAsync(Ollama, CancellationToken.None);

        Assert.False(first.Clear);
        Assert.True(second.Clear);
    }

    [Fact]
    public async Task Two_ollamas_on_different_computers_are_kept_apart()
    {
        var ollama = new FakeCardOllama();
        GraphicsCardGuard guard = ollama.Guard(new ManualClock());
        await guard.EnsureClearAsync(new Uri("http://worker-a.example.test:11434/"), CancellationToken.None);
        ollama.Loaded.Add(("small-router:latest", Gigabyte));

        CardVerdict other = await guard.EnsureClearAsync(new Uri("http://worker-b.example.test:11434/"), CancellationToken.None);

        Assert.Equal(["small-router:latest"], other.Unloaded);
    }

    [Fact]
    public async Task The_handler_turns_a_chat_request_away_with_the_reason_when_the_card_is_busy_and_does_not_send_it_on()
    {
        var ollama = new FakeCardOllama { WillUnload = false };
        ollama.Loaded.Add(("stuck-model:latest", 6 * Gigabyte));
        var engine = new Recording();
        using var client = new HttpClient(new GraphicsCardGuardHandler(ollama.Guard(), engine, NullLogger.Instance));

        using HttpResponseMessage response = await client.PostAsync(
            "http://127.0.0.1:19239/v1/chat/completions", new StringContent("{}"));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Contains("stuck-model:latest", body.RootElement.GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Empty(engine.Paths);
    }

    [Fact]
    public async Task The_handler_sends_a_chat_request_on_once_the_card_is_cleared_and_passes_every_other_request_untouched()
    {
        var ollama = new FakeCardOllama();
        ollama.Loaded.Add(("small-router:latest", 3 * Gigabyte));
        var engine = new Recording();
        using var client = new HttpClient(new GraphicsCardGuardHandler(ollama.Guard(), engine, NullLogger.Instance));

        using HttpResponseMessage models = await client.GetAsync("http://127.0.0.1:19239/v1/models");
        Assert.Equal(0, ollama.Reads);

        using HttpResponseMessage chat = await client.PostAsync("http://127.0.0.1:19239/v1/chat/completions", new StringContent("{}"));

        Assert.Equal(HttpStatusCode.OK, chat.StatusCode);
        Assert.Equal(["/v1/models", "/v1/chat/completions"], engine.Paths);
        Assert.Equal(["small-router:latest keep_alive 0"], ollama.Unloads);
    }

    [Theory]
    [InlineData("http://127.0.0.1:19239/v1/chat/completions", "http://127.0.0.1:11434/")]
    [InlineData("http://127.0.0.1:10100/inference/v1/chat/completions", "http://127.0.0.1:11434/")]
    [InlineData("http://worker-a.example.test:19239/v1", "http://worker-a.example.test:11434/")]
    public void The_ollama_beside_an_engine_is_on_the_same_computer_at_ollamas_own_port(string engine, string expected) =>
        Assert.Equal(new Uri(expected), GraphicsCardGuard.OllamaRootBeside(new Uri(engine)));
}
