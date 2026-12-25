using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.Logging;

namespace AgentFleet.Tests;

/// <summary>
/// Before the Ollama on this computer loads a model, the memory of the graphics card is read as it is for the one-model engines: a card that
/// a game or another program fills refuses the load, while whatever Ollama holds itself never does. Nothing here reaches a real server or card.
/// </summary>
[Collection(JunieEnvironment.Collection)]
public sealed class OllamaCardMemoryTests : IDisposable
{
    private const int Total = 16376;
    private const int Desktop = 1900;
    private const int Full = 14000;
    private const int LoadedModelMiB = 3814;
    private const string OtherModel = "other-model:7b";
    private const string LocalStrata = "http://127.0.0.1:8080/v1";
    private static readonly Uri LocalOllama = new("http://127.0.0.1:11434/");

    private readonly JunieEnvironment _environment = new();
    private readonly FakeCardComputer _computer = new();
    private readonly ManualClock _clock = new();
    private readonly RecordingLogger _log = new();
    private Func<CardMemoryReading> _card = () => Used(Desktop);
    private Action _onPause = () => { };
    private int _reads;
    private int _pauses;

    public void Dispose() => _environment.Dispose();

    private static CardMemoryReading Used(int mib) => new(true, new CardMemory(mib, Total));

    private GraphicsCardGuard Guard(params FleetNodeDefinition[] machines)
    {
        var guard = new GraphicsCardGuard(() => new HttpClient(_computer, disposeHandler: false), _clock,
            (_, _) =>
            {
                _pauses++;
                _onPause();
                return Task.CompletedTask;
            })
        {
            ReadMemory = _ =>
            {
                _reads++;
                return Task.FromResult(_card());
            }
        };
        guard.UseLogger(_log);
        guard.UseMachines(machines);
        return guard;
    }

    private async Task<HttpResponseMessage> AskAsync(GraphicsCardGuard guard, string model = FakeCardComputer.OllamaModel, Uri? ollama = null, object? options = null)
    {
        using var client = new HttpClient(new OllamaCardGuardHandler(guard, _log, _computer), disposeHandler: false);
        return await client.PostAsJsonAsync(new Uri(ollama ?? LocalOllama, "api/chat"), new { model, messages = Array.Empty<object>(), options });
    }

    private async Task<HttpStatusCode> StatusAsync(GraphicsCardGuard guard, string model = FakeCardComputer.OllamaModel) =>
        (await AskAsync(guard, model)).StatusCode;

    // Sends a question that Ollama answers only when the source is set, and comes back once Ollama has it.
    private async Task<(Task<HttpStatusCode> Answer, TaskCompletionSource MayAnswer)> StartAsync(GraphicsCardGuard guard)
    {
        var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var mayAnswer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _computer.DuringOllamaChat = () =>
        {
            _computer.DuringOllamaChat = null;
            arrived.SetResult();
            return mayAnswer.Task;
        };
        Task<HttpStatusCode> answer = StatusAsync(guard);
        await arrived.Task;
        return (answer, mayAnswer);
    }

    private int Questions => _computer.Count("11434 /api/chat");

    [Theory]
    [InlineData(Desktop, true)]
    [InlineData(Total / 4, true)]
    [InlineData((Total / 4) + 1, false)]
    public async Task A_model_is_loaded_only_when_other_programs_leave_room_on_the_card(int used, bool clear)
    {
        _card = () => Used(used);

        HttpResponseMessage answer = await AskAsync(Guard());

        Assert.Equal(clear ? HttpStatusCode.OK : HttpStatusCode.Conflict, answer.StatusCode);
        Assert.Equal(clear ? 1 : 0, Questions);
        if (!clear)
        {
            Assert.Contains($"too little free memory for the model of Ollama: {used} of {Total} MiB are in use", await answer.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            Assert.Equal(LogLevel.Error, Assert.Single(_log.Entries).Level);
        }
    }

    [Fact]
    public async Task A_model_ollama_has_loaded_answers_on_a_full_card_without_a_reading()
    {
        _computer.OllamaLoaded = true;
        _card = () => Used(Full);

        Assert.Equal(HttpStatusCode.OK, await StatusAsync(Guard(), "small-model"));
        Assert.Equal(0, _reads);
    }

    [Theory]
    [InlineData(Desktop, HttpStatusCode.OK)]
    [InlineData(Full - LoadedModelMiB, HttpStatusCode.Conflict)]
    public async Task What_ollama_holds_itself_does_not_count_against_its_next_model(int others, HttpStatusCode expected)
    {
        _computer.OllamaLoaded = true;
        _card = () => Used(others + LoadedModelMiB);

        Assert.Equal(expected, await StatusAsync(Guard(), OtherModel));
    }

    [Fact]
    public async Task A_model_kept_on_the_processor_needs_no_room()
    {
        _card = () => Used(Full);

        Assert.Equal(HttpStatusCode.OK, (await AskAsync(Guard(), options: new { num_gpu = 0 })).StatusCode);
        Assert.Equal(0, _reads);
    }

    [Fact]
    public async Task An_ollama_on_another_computer_is_asked_nothing_extra()
    {
        _card = () => Used(Full);

        HttpResponseMessage answer = await AskAsync(Guard(), ollama: new Uri($"http://{FakeCardComputer.Host}:11434/"));

        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Equal(0, _reads);
        Assert.Equal(["11434 /api/chat"], _computer.Seen);
    }

    [Fact]
    public async Task Without_an_nvidia_card_later_requests_ask_nothing_extra()
    {
        _card = () => CardMemoryReading.NoCard;
        GraphicsCardGuard guard = Guard();
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(guard));
        _computer.Seen.Clear();

        Assert.Equal(HttpStatusCode.OK, await StatusAsync(guard, OtherModel));

        Assert.Equal(1, _reads);
        Assert.Equal(["11434 /api/chat"], _computer.Seen);
    }

    [Fact]
    public async Task Side_by_side_requests_read_the_card_once_and_a_model_that_is_still_loading_does_not_count_against_them()
    {
        GraphicsCardGuard guard = Guard();
        (Task<HttpStatusCode> first, TaskCompletionSource loading) = await StartAsync(guard);
        _card = () => Used(Full);

        Task<HttpStatusCode>[] others = [StatusAsync(guard), StatusAsync(guard), StatusAsync(guard, OtherModel)];
        Assert.All(await Task.WhenAll(others), status => Assert.Equal(HttpStatusCode.OK, status));
        Assert.Equal(1, _reads);
        Assert.Equal(0, _pauses);
        loading.SetResult();
        Assert.Equal(HttpStatusCode.OK, await first);
    }

    [Fact]
    public async Task While_a_loaded_model_answers_another_one_still_needs_room()
    {
        _computer.OllamaLoaded = true;
        _card = () => Used(Full);
        GraphicsCardGuard guard = Guard();
        (Task<HttpStatusCode> first, TaskCompletionSource answering) = await StartAsync(guard);

        Assert.Equal(HttpStatusCode.Conflict, await StatusAsync(guard, OtherModel));

        answering.SetResult();
        Assert.Equal(HttpStatusCode.OK, await first);
    }

    [Fact]
    public async Task Memory_that_is_still_being_given_back_is_waited_for()
    {
        _card = () => Used(_pauses < 3 ? Full : Desktop);

        Assert.Equal(HttpStatusCode.OK, await StatusAsync(Guard()));
        Assert.Equal(3, _pauses);
    }

    [Fact]
    public async Task A_model_that_another_program_had_ollama_load_meanwhile_is_let_through()
    {
        _card = () => Used(Full);
        _onPause = () => _computer.OllamaLoaded = true;

        Assert.Equal(HttpStatusCode.OK, await StatusAsync(Guard()));
        Assert.Equal(1, _pauses);
    }

    [Fact]
    public async Task After_a_refusal_the_next_requests_share_its_reading_and_do_not_wait()
    {
        _card = () => Used(Full);
        GraphicsCardGuard guard = Guard();
        Assert.Equal(HttpStatusCode.Conflict, await StatusAsync(guard));
        Assert.True(_pauses > 0);
        (_reads, _pauses) = (0, 0);

        Assert.All(await Task.WhenAll(StatusAsync(guard), StatusAsync(guard)), status => Assert.Equal(HttpStatusCode.Conflict, status));
        Assert.Equal((0, 0), (_reads, _pauses));

        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.Conflict, await StatusAsync(guard));
        Assert.Equal((1, 0), (_reads, _pauses));

        _clock.Advance(TimeSpan.FromSeconds(10));
        _card = () => Used(_pauses < 3 ? Full : Desktop);
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(guard));
    }

    [Fact]
    public async Task A_card_that_cannot_be_read_twice_refuses_the_load()
    {
        _card = () => CardMemoryReading.Failed;

        HttpResponseMessage answer = await AskAsync(Guard());

        Assert.Equal(HttpStatusCode.Conflict, answer.StatusCode);
        Assert.Contains("could not be read", await answer.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(6000, 10000, HttpStatusCode.OK)]
    [InlineData(Desktop, 15000, HttpStatusCode.Conflict)]
    public async Task The_figure_of_the_machine_that_names_the_model_replaces_the_general_rule(int used, int needed, HttpStatusCode expected)
    {
        _card = () => Used(used);

        GraphicsCardGuard guard = Guard(FakeCardComputer.Ollama("http://localhost:11434/v1") with { FreeGraphicsMemoryMiB = needed });

        Assert.Equal(expected, await StatusAsync(guard));
    }

    [Fact]
    public async Task An_engine_that_gave_its_model_back_for_a_load_that_is_refused_is_logged_and_may_have_the_card_again()
    {
        FleetNodeDefinition strata = FakeCardComputer.Strata(LocalStrata);
        _computer.StrataLoaded = true;
        _card = () => Used(Full);
        GraphicsCardGuard guard = Guard(strata);

        Assert.Equal(HttpStatusCode.Conflict, await StatusAsync(guard));

        Assert.Contains(_log.Messages, line => line.Contains("Unloaded: the model of Strata.", StringComparison.Ordinal) && line.EndsWith("Result: refused.", StringComparison.Ordinal));
        _card = () => Used(Desktop);
        using CardLease lease = await guard.ForEngineAsync(strata.OpenAiEndpoint, CancellationToken.None);
        Assert.True(lease.Verdict.Clear);
    }
}
