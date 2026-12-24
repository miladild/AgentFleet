using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace AgentFleet.Tests;

/// <summary>The same question to both models of a training job, over HTTP and against a fake Ollama.</summary>
public sealed class ModelLabAskTests : IDisposable
{
    private const string JobId = "0123456789abcdef0123456789abcdef";
    private const string Route = $"/api/model-lab/training/{JobId}/ask";
    private const string Untouched = "lab-tone-base";
    private const string Trained = "lab-tone";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "model-lab-ask-" + Guid.NewGuid().ToString("N"));
    private readonly ModelLabTrainingStore _jobs;
    private readonly LabJobGate _gate = new();
    private readonly AskedOllama _ollama = new();
    private bool _planBusy;
    private int _cardsHeld;
    private int _cardsTaken;
    private CardVerdict _verdict = CardVerdict.Free;

    public ModelLabAskTests()
    {
        _jobs = new ModelLabTrainingStore(Path.Combine(_folder, "training.json"));
        _ollama.CardHeld = () => Volatile.Read(ref _cardsHeld) == 1;
    }

    public void Dispose()
    {
        _ollama.Dispose();
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    /// <summary>An Ollama that lists two models, answers a chat with the model's name, and can hold, fail or not run at all.</summary>
    private sealed class AskedOllama : HttpMessageHandler
    {
        private readonly List<(string Call, JsonElement Body)> _calls = [];

        /// <summary>False makes every call fail, as when nothing listens on the port.</summary>
        public bool Runs { get; set; } = true;

        /// <summary>The model whose chats fail, or null.</summary>
        public string? Broken { get; set; }

        /// <summary>Chats wait for this before they are answered.</summary>
        public Task Answering { get; set; } = Task.CompletedTask;

        /// <summary>Whether the card is held now. Every chat checks it.</summary>
        public Func<bool> CardHeld { get; set; } = () => true;

        /// <summary>The names in the model list.</summary>
        public string[] Installed { get; set; } = [Untouched + ":latest", Trained + ":latest"];

        /// <summary>The chats and unloads in order, such as "chat lab-tone".</summary>
        public string[] Calls
        {
            get
            {
                lock (_calls)
                {
                    return [.. _calls.Select(call => call.Call)];
                }
            }
        }

        /// <summary>The bodies of the chats, in order.</summary>
        public JsonElement[] Chats
        {
            get
            {
                lock (_calls)
                {
                    return [.. _calls.Where(call => call.Call.StartsWith("chat", StringComparison.Ordinal)).Select(call => call.Body)];
                }
            }
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (!Runs)
            {
                throw new HttpRequestException("connection refused");
            }

            string path = request.RequestUri!.AbsolutePath;
            if (path == "/api/tags")
            {
                return Json(HttpStatusCode.OK, new { models = Installed.Select(name => new { name }) });
            }

            JsonElement body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken)).RootElement.Clone();
            string model = body.GetProperty("model").GetString()!;
            bool chat = path == "/api/chat";
            lock (_calls)
            {
                _calls.Add(($"{(chat ? "chat" : "unload")} {model}", body));
            }

            Assert.True(CardHeld(), "The card must be held for every chat and unload.");
            if (!chat)
            {
                Assert.Equal("/api/generate", path);
                Assert.Equal(0, body.GetProperty("keep_alive").GetInt32());
                return Json(HttpStatusCode.OK, new { done = true });
            }

            await Answering.WaitAsync(cancellationToken);
            return model == Broken
                ? Json(HttpStatusCode.InternalServerError, new { error = "the runner stopped" })
                : Json(HttpStatusCode.OK, new { message = new { role = "assistant", content = $"Answer of {model}\n" } });
        }

        private static HttpResponseMessage Json(HttpStatusCode status, object body) =>
            new(status) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
    }

    private void SaveJob(string status = ModelLabTrainingStatus.Done, bool baseline = true, bool trained = true)
    {
        List<ModelLabTrainingModel> models = [];
        if (baseline) models.Add(new ModelLabTrainingModel(ModelLabTrainingService.BaselineKind, Untouched, ToolsSupported: true));
        if (trained) models.Add(new ModelLabTrainingModel(ModelLabTrainingService.TrainedKind, Trained, ToolsSupported: true));
        _jobs.Save(new ModelLabTrainingJob
        {
            Id = JobId, Name = "tone", BaseModel = "unsloth/Qwen3-0.6B", StockModel = "qwen3:0.6b", DatasetId = "ds1",
            Status = status, Stage = "done", CreatedUtc = DateTimeOffset.UnixEpoch, Models = models,
            Distro = "Ubuntu", Home = "/home/tester", JobDir = "/job", DatasetWslPath = "/data", ScriptWslPath = "/script",
        });
    }

    private Task<CardLease> TakeCard(CancellationToken ct)
    {
        Interlocked.Increment(ref _cardsTaken);
        if (!_verdict.Clear)
        {
            return Task.FromResult(new CardLease(_verdict));
        }

        Interlocked.Increment(ref _cardsHeld);
        return Task.FromResult(new CardLease(_verdict, () => Interlocked.Decrement(ref _cardsHeld), () => new MemoryStream()));
    }

    private async Task<IHost> StartHostAsync(TimeSpan? answerLimit = null)
    {
        TestHttpClientFactory clients = TestHttpClientFactory.Shared(_ollama);
        var asks = new ModelLabAskService(
            _jobs, _gate, () => _planBusy, TakeCard, new ModelLabOllama(clients), new ModelLabChat(clients),
            () => new Uri("http://127.0.0.1:1/"), answerLimit);
        return await new HostBuilder()
            .ConfigureWebHost(web => web
                .UseTestServer()
                .ConfigureServices(services => services.AddRouting())
                .Configure(app =>
                {
                    app.UseRouting();
                    app.UseEndpoints(endpoints => ModelLabAskEndpoints.Map(endpoints, asks));
                }))
            .StartAsync();
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> AskAsync(IHost host, string question = "Is it blue?", string route = Route)
    {
        using var content = new StringContent(JsonSerializer.Serialize(new { question }), Encoding.UTF8, "application/json");
        HttpResponseMessage response = await host.GetTestClient().PostAsync(route, content);
        return (response.StatusCode, await BodyOf(response));
    }

    private static async Task<JsonElement> BodyOf(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    private static async Task<JsonElement> ReadAsync(IHost host) =>
        (await BodyOf(await host.GetTestClient().GetAsync(Route))).GetProperty("ask");

    private static async Task<JsonElement> UntilAsync(IHost host, Func<JsonElement, bool> reached)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (true)
        {
            JsonElement ask = await ReadAsync(host);
            if (reached(ask)) return ask;
            await Task.Delay(10, limit.Token);
        }
    }

    private static Task<JsonElement> EndAsync(IHost host) => UntilAsync(host, ask => ask.GetProperty("status").GetString() != "running");

    private void AssertEverythingIsFree()
    {
        Assert.Null(_gate.HeldBy);
        Assert.Equal(0, _cardsHeld);
    }

    [Fact]
    public async Task Both_models_get_the_same_question_with_the_same_options_and_each_is_unloaded_before_the_next()
    {
        SaveJob();
        using IHost host = await StartHostAsync();

        (HttpStatusCode status, JsonElement started) = await AskAsync(host, "  Is it blue?  ");
        JsonElement ask = await EndAsync(host);

        Assert.Equal(HttpStatusCode.Accepted, status);
        Assert.Equal("""{"question":"Is it blue?","status":"running","baseline":null,"trained":null,"error":null}""", started.GetRawText());
        Assert.Equal("done", ask.GetProperty("status").GetString());
        Assert.Equal(Untouched, ask.GetProperty("baseline").GetProperty("model").GetString());
        Assert.Equal("Answer of lab-tone-base", ask.GetProperty("baseline").GetProperty("text").GetString());
        Assert.Equal("Answer of lab-tone", ask.GetProperty("trained").GetProperty("text").GetString());
        Assert.True(ask.GetProperty("trained").GetProperty("seconds").GetDouble() >= 0);
        Assert.Equal(["chat lab-tone-base", "unload lab-tone-base", "chat lab-tone", "unload lab-tone"], _ollama.Calls);

        JsonElement[] chats = _ollama.Chats;
        Assert.Equal("Is it blue?", chats[0].GetProperty("messages")[0].GetProperty("content").GetString());
        Assert.Equal(chats[0].GetProperty("messages").GetRawText(), chats[1].GetProperty("messages").GetRawText());
        Assert.Equal(chats[0].GetProperty("options").GetRawText(), chats[1].GetProperty("options").GetRawText());
        Assert.Equal(0, chats[0].GetProperty("options").GetProperty("temperature").GetInt32());
        Assert.True(chats[0].GetProperty("options").TryGetProperty("seed", out _));
        AssertEverythingIsFree();
    }

    [Fact]
    public async Task A_job_without_an_untouched_copy_asks_only_the_trained_model()
    {
        SaveJob(baseline: false);
        using IHost host = await StartHostAsync();

        await AskAsync(host);
        JsonElement ask = await EndAsync(host);

        Assert.Equal("done", ask.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, ask.GetProperty("baseline").ValueKind);
        Assert.Equal(["chat lab-tone", "unload lab-tone"], _ollama.Calls);
    }

    [Fact]
    public async Task While_a_question_runs_the_gate_names_it_and_a_second_one_is_refused()
    {
        SaveJob();
        var answering = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ollama.Answering = answering.Task;
        using IHost host = await StartHostAsync();

        await AskAsync(host);
        string? heldBy = _gate.HeldBy;
        (HttpStatusCode second, _) = await AskAsync(host, "Another one?");
        answering.SetResult();
        JsonElement ask = await EndAsync(host);

        Assert.Equal("question", heldBy);
        Assert.Equal(HttpStatusCode.Conflict, second);
        Assert.Equal("Is it blue?", ask.GetProperty("question").GetString());
        Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(host, "Another one?")).Status);
        await EndAsync(host);
    }

    [Fact]
    public async Task A_failure_of_the_trained_model_keeps_the_first_answer_unloads_the_model_and_frees_everything()
    {
        SaveJob();
        _ollama.Broken = Trained;
        using IHost host = await StartHostAsync();

        await AskAsync(host);
        JsonElement ask = await EndAsync(host);

        Assert.Equal("failed", ask.GetProperty("status").GetString());
        Assert.Equal("Ollama could not get an answer from lab-tone: the runner stopped", ask.GetProperty("error").GetString());
        Assert.Equal("Answer of lab-tone-base", ask.GetProperty("baseline").GetProperty("text").GetString());
        Assert.Equal(JsonValueKind.Null, ask.GetProperty("trained").ValueKind);
        Assert.Equal("unload lab-tone", _ollama.Calls[^1]);
        AssertEverythingIsFree();
    }

    [Fact]
    public async Task A_model_that_takes_too_long_is_unloaded_and_the_question_fails()
    {
        SaveJob();
        _ollama.Answering = new TaskCompletionSource().Task;
        using IHost host = await StartHostAsync(answerLimit: TimeSpan.FromMilliseconds(50));

        await AskAsync(host);
        JsonElement ask = await EndAsync(host);

        Assert.Equal("failed", ask.GetProperty("status").GetString());
        Assert.Contains("did not answer within", ask.GetProperty("error").GetString());
        Assert.Equal(["chat lab-tone-base", "unload lab-tone-base"], _ollama.Calls);
        AssertEverythingIsFree();
    }

    [Fact]
    public async Task A_card_that_does_not_come_free_ends_the_question_with_the_reason_and_asks_no_model()
    {
        SaveJob();
        _verdict = new CardVerdict(false, [], "Another engine is still answering.");
        using IHost host = await StartHostAsync();

        await AskAsync(host);
        JsonElement ask = await EndAsync(host);

        Assert.Equal("failed", ask.GetProperty("status").GetString());
        Assert.Equal("Another engine is still answering.", ask.GetProperty("error").GetString());
        Assert.Empty(_ollama.Calls);
        AssertEverythingIsFree();
    }

    [Fact]
    public async Task An_ollama_that_does_not_run_is_refused_with_409_and_the_card_is_not_touched()
    {
        SaveJob();
        _ollama.Runs = false;
        using IHost host = await StartHostAsync();

        (HttpStatusCode status, JsonElement body) = await AskAsync(host);

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.StartsWith("Ollama is not running", body.GetProperty("error").GetString());
        Assert.Equal(0, _cardsTaken);
        Assert.Equal(JsonValueKind.Null, (await ReadAsync(host)).ValueKind);
        AssertEverythingIsFree();
    }

    [Fact]
    public async Task A_model_that_was_removed_from_ollama_is_refused_with_409_and_its_name()
    {
        SaveJob();
        _ollama.Installed = [Untouched + ":latest"];
        using IHost host = await StartHostAsync();

        (HttpStatusCode status, JsonElement body) = await AskAsync(host);

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("Ollama no longer has the model lab-tone.", body.GetProperty("error").GetString());
        AssertEverythingIsFree();
    }

    [Fact]
    public async Task A_running_or_approved_plan_refuses_the_question_and_frees_the_gate()
    {
        SaveJob();
        _planBusy = true;
        using IHost host = await StartHostAsync();

        (HttpStatusCode status, JsonElement body) = await AskAsync(host);

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.StartsWith("A plan is running or approved", body.GetProperty("error").GetString());
        AssertEverythingIsFree();
    }

    [Fact]
    public async Task Another_lab_job_refuses_the_question()
    {
        SaveJob();
        using LabJobLease? training = _gate.TryAcquire(ModelLabTrainingService.JobKind);
        using IHost host = await StartHostAsync();

        (HttpStatusCode status, JsonElement body) = await AskAsync(host);

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.StartsWith("A model lab training job is running", body.GetProperty("error").GetString());
    }

    [Theory]
    [InlineData("running", true)]
    [InlineData("failed", true)]
    [InlineData("done", false)]
    public async Task Only_a_finished_job_with_a_trained_model_can_be_asked(string jobStatus, bool trained)
    {
        SaveJob(jobStatus, trained: trained);
        using IHost host = await StartHostAsync();

        Assert.Equal(HttpStatusCode.Conflict, (await AskAsync(host)).Status);
        AssertEverythingIsFree();
    }

    [Theory]
    [InlineData(0, HttpStatusCode.BadRequest)]
    [InlineData(4000, HttpStatusCode.Accepted)]
    [InlineData(4001, HttpStatusCode.BadRequest)]
    public async Task A_question_has_1_to_4000_characters(int length, HttpStatusCode expected)
    {
        SaveJob();
        using IHost host = await StartHostAsync();

        Assert.Equal(expected, (await AskAsync(host, new string('a', length))).Status);
        if (expected == HttpStatusCode.Accepted) await EndAsync(host);
    }

    [Fact]
    public async Task An_unknown_job_answers_404_to_a_question_and_to_a_read()
    {
        using IHost host = await StartHostAsync();

        Assert.Equal(HttpStatusCode.NotFound, (await AskAsync(host)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await host.GetTestClient().GetAsync(Route)).StatusCode);
    }
}
