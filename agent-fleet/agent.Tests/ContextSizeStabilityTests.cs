#pragma warning disable MAAI001

using System.Net;
using System.Text;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

/// <summary>
/// What a model server needs to reuse its work on a prompt: the window asked for stays the same inside one round of a plan step
/// (a changed window reloads the model), and the older part of a shortened conversation stays word for word the same from one
/// call to the next.
/// </summary>
public sealed class ContextSizeStabilityTests
{
    // Records every request it receives and answers with a fixed text.
    private sealed class Recorder : ChatClientStub
    {
        public readonly List<PrefixSample> Samples = [];
        public readonly List<IReadOnlyList<ChatMessage>> Sent = [];

        public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            List<ChatMessage> list = [.. messages];
            Sent.Add(list);
            Samples.Add(PrefixSample.Of(list, options, null));
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "ok")));
        }
    }

    private sealed class ShowNothing : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}", Encoding.UTF8, "application/json") });
    }

    private static ContextSizeChatClient NodeClient(Recorder recorder, int maximum) =>
        new(recorder, new HttpClient(new ShowNothing()) { BaseAddress = new Uri("http://node:11434/") }, NullLogger.Instance,
            new ContextSizeSettings("m", maximum));

    // A single user message of the given number of characters.
    private static List<ChatMessage> Prompt(int characters) => [new ChatMessage(ChatRole.User, new string('x', characters))];

    private static IDisposable InRound(StepToolActivity round) =>
        RunnerCallContext.EnterTelemetry(new RunnerCallContext.Telemetry(false, null, false, null, Round: round));

    private static async Task Ask(ContextSizeChatClient client, int characters, StepToolActivity round)
    {
        using (InRound(round))
        {
            await client.GetResponseAsync(Prompt(characters));
        }
    }

    [Fact]
    public async Task Num_ctx_never_decreases_across_the_calls_of_one_round_even_on_a_fresh_client()
    {
        // The first call of the round needs a big window; the later calls are small and go to a client that has no memory of it
        // (another connection to the same machine, or a node-wide memory that ran out).
        var round = new StepToolActivity();
        var first = new Recorder();
        var second = new Recorder();
        await Ask(NodeClient(first, 131072), 50_000, round);
        await Ask(NodeClient(second, 131072), 1_000, round);
        await Ask(NodeClient(second, 131072), 2_000, round);

        int big = first.Samples[0].NumCtx;
        Assert.True(big > ContextSizeChatClient.SmallestSize);
        Assert.All(second.Samples, sample => Assert.Equal(big, sample.NumCtx));
    }

    [Fact]
    public async Task Num_ctx_of_a_round_is_a_single_value_in_the_round_summary()
    {
        var round = new StepToolActivity();
        var tally = new PrefixTally();
        var client = new Recorder();
        foreach (int characters in new[] { 60_000, 1_000, 30_000, 500 })
        {
            await Ask(NodeClient(client, 131072), characters, round);
        }

        foreach (PrefixSample sample in client.Samples)
        {
            tally.Add(sample);
        }

        string described = tally.Describe();
        Assert.Contains($"num_ctx={client.Samples[0].NumCtx} x4", described);
        Assert.Equal(round.WindowFloor, client.Samples[0].NumCtx);
    }

    [Fact]
    public async Task Num_ctx_never_goes_above_the_nodes_context_length()
    {
        var round = new StepToolActivity();
        var big = new Recorder();
        var small = new Recorder();
        await Ask(NodeClient(big, 131072), 200_000, round);
        Assert.True(big.Samples[0].NumCtx > 32768);

        // The same round on a node with a shorter window: its length is the limit, whatever the round used elsewhere.
        await Ask(NodeClient(small, 16384), 500, round);
        Assert.Equal(16384, small.Samples[0].NumCtx);
    }

    [Fact]
    public async Task Every_call_of_a_round_asks_for_the_nodes_context_length_from_the_first()
    {
        // Prompts of very different sizes: the window is the node's configured length for the first call and every later one.
        var recorder = new Recorder();
        var round = new StepToolActivity();
        foreach (int characters in new[] { 500, 30_000, 2_000, 60_000, 500 })
        {
            await Ask(NodeClient(recorder, 24576), characters, round);
        }

        Assert.Equal(5, recorder.Samples.Count);
        Assert.All(recorder.Samples, sample => Assert.Equal(24576, sample.NumCtx));
    }

    [Fact]
    public async Task A_new_round_also_starts_at_the_nodes_context_length()
    {
        var recorder = new Recorder();
        await Ask(NodeClient(recorder, 24576), 60_000, new StepToolActivity());
        await Ask(NodeClient(recorder, 24576), 500, new StepToolActivity());

        Assert.All(recorder.Samples, sample => Assert.Equal(24576, sample.NumCtx));
    }

    [Fact]
    public async Task A_call_outside_any_round_is_sized_as_before()
    {
        var recorder = new Recorder();
        await NodeClient(recorder, 131072).GetResponseAsync(Prompt(500));
        Assert.Equal(ContextSizeChatClient.SmallestSize, recorder.Samples[0].NumCtx);
    }

    // The conversation after a number of tool rounds, shortened to a budget as the client does before sending.
    private static async Task<List<string>> Shortened(MafContextWindowFitter fitter, int rounds, double scale)
    {
        List<ChatMessage> input = ContextWindowTestHelper.BuildConversation(rounds);
        IReadOnlyList<ChatMessage> fitted = await fitter.FitAsync(input, null, 20_000, scale, CancellationToken.None);
        return [.. fitted.Select(ContextWindowTestHelper.Signature)];
    }

    private static bool StartsWith(List<string> later, List<string> earlier) =>
        later.Count >= earlier.Count && earlier.SequenceEqual(later.Take(earlier.Count));

    [Fact]
    public async Task Collapsed_earlier_messages_are_identical_on_the_next_call()
    {
        var fitter = new MafContextWindowFitter(collapseToolResults: true);
        List<string> previous = await Shortened(fitter, 15, 1.0);
        Assert.Contains(previous, text => text.Contains(CollapsedToolCalls.EarlierCallsSummary));

        // The first call after the conversation outgrew the window collapsed its oldest turns; the next two only add to the end.
        for (int rounds = 16; rounds <= 17; rounds++)
        {
            List<string> next = await Shortened(fitter, rounds, 1.0);
            Assert.True(StartsWith(next, previous), $"the start of the prompt changed between {rounds - 1} and {rounds} rounds");
            Assert.True(next.Count > previous.Count);
            previous = next;
        }
    }

    [Fact]
    public async Task The_start_of_a_shortened_conversation_changes_only_now_and_then()
    {
        var fitter = new MafContextWindowFitter(collapseToolResults: true);
        List<string> previous = await Shortened(fitter, 15, 1.0);
        int changed = 0;
        const int calls = 40;
        for (int rounds = 16; rounds < 16 + calls; rounds++)
        {
            List<string> next = await Shortened(fitter, rounds, 1.0);
            if (!StartsWith(next, previous))
            {
                changed++;
            }

            previous = next;
        }

        // Shortened in steps of a quarter of the budget: at most one call in three starts differently.
        Assert.True(changed * 3 <= calls, $"{changed} of {calls} calls changed the start of the prompt");
    }

    [Fact]
    public async Task A_prompt_that_fits_is_sent_unchanged()
    {
        var fitter = new MafContextWindowFitter(collapseToolResults: true);
        List<ChatMessage> input = ContextWindowTestHelper.BuildConversation(3);
        IReadOnlyList<ChatMessage> fitted = await fitter.FitAsync(input, null, 20_000, 1.0, CancellationToken.None);
        Assert.Same(input, fitted);
    }
}
