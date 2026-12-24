using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace AgentFleet.Tests;

public sealed class ModelLabRegistrarTests : IDisposable
{
    private const string Hub = "hub";
    private const string HubUrl = "http://hub.example.test:11434/v1";
    private static readonly Uri LocalOllama = new("http://127.0.0.1:11434/");
    private const string Stock = "qwen3-coder:30b";
    private const string Tags = "GET /api/tags";
    private const string Show = "POST /api/show";
    private const string Create = "POST /api/create";
    private const string Delete = "DELETE /api/delete";
    private const string FileName = "tuned.gguf";
    private static readonly byte[] ModelBytes = Encoding.UTF8.GetBytes("GGUF test model bytes");
    private static readonly string Digest = "sha256:" + Convert.ToHexString(SHA256.HashData(ModelBytes)).ToLowerInvariant();
    private static readonly string BlobHead = "HEAD /api/blobs/" + Digest;
    private static readonly string BlobPost = "POST /api/blobs/" + Digest;

    // The longest the stop test waits for the create to reach the fake machine, and then for the register to end after the stop, before it fails instead of hanging.
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(30);

    private const string FullShow = """{"template":"{{ .Prompt }}","renderer":"qwen3-coder","parser":"qwen3-coder","system":"You are a coder.","parameters":"temperature 0.7\nnum_ctx 4096\nstop \"<|im_end|>\"\nstop \"<|endoftext|>\"","capabilities":["completion","tools"]}""";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "model-lab-registrar-tests-" + Guid.NewGuid().ToString("N"));
    private readonly string _modelPath;

    public ModelLabRegistrarTests()
    {
        Directory.CreateDirectory(_folder);
        _modelPath = Path.Combine(_folder, FileName);
        File.WriteAllBytes(_modelPath, ModelBytes);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private static FleetNodeConfig HubNode(string? api = null) => new(Hub, HubUrl, Stock, "this computer", Fallback: true, Api: api);

    private FleetOptions Options(params FleetNodeConfig[] nodes)
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["FLEET_CONFIG_PATH"] = Path.Combine(_folder, "fleet.config.json")
            })
            .Build();
        var configStore = new FleetConfigStore(configuration);
        FleetOptions options = FleetOptions.Load(configuration, configStore);
        options.ReplaceNodes(configStore.Current with { Nodes = nodes });
        return options;
    }

    private ModelLabStore Store() => new(Path.Combine(_folder, "model-lab-variants.json"));

    private ModelLabRegistrar Registrar(ModelLabFakeOllama ollama, params FleetNodeConfig[] nodes) =>
        new(Options(nodes.Length == 0 ? new[] { HubNode() } : nodes), Store(), TestHttpClientFactory.Shared(ollama), LocalOllama);

    // A hub with the stock model installed, no copy of the file on it yet, and a reply to every call the register makes.
    private static ModelLabFakeOllama Ready(string show = FullShow)
    {
        var ollama = new ModelLabFakeOllama();
        ollama.Replies[Tags] = (HttpStatusCode.OK, """{"models":[{"name":"qwen3-coder:30b"}]}""");
        ollama.Replies[Show] = (HttpStatusCode.OK, show);
        ollama.Replies[BlobHead] = (HttpStatusCode.NotFound, string.Empty);
        ollama.Replies[BlobPost] = (HttpStatusCode.Created, string.Empty);
        ollama.Replies[Create] = (HttpStatusCode.OK, """{"status":"success"}""");
        return ollama;
    }

    private static JsonElement CreateBody(ModelLabFakeOllama ollama)
    {
        using JsonDocument document = JsonDocument.Parse(ollama.CallsTo(HttpMethod.Post, "/api/create").Single().Body);
        return document.RootElement.Clone();
    }

    private Task<ModelLabVariant> Register(ModelLabRegistrar registrar, string kind = "baseline", string name = "test") =>
        registrar.RegisterAsync(kind, name, _modelPath, Stock, CancellationToken.None);

    [Fact]
    public async Task Register_uploads_the_missing_file_then_creates_the_model_from_it_with_the_stock_template()
    {
        var ollama = Ready();
        ModelLabRegistrar registrar = Registrar(ollama);

        ModelLabVariant variant = await Register(registrar);

        Assert.Equal("lab-test", variant.Name);
        Assert.Equal("baseline", variant.Kind);
        Assert.Equal(Hub, variant.Node);
        Assert.Equal(Stock, variant.BaseModel);
        Assert.Equal("You are a coder.", variant.System);
        Assert.True(variant.ToolsSupported);

        ModelLabFakeOllama.Call upload = Assert.Single(ollama.CallsTo(HttpMethod.Post, "/api/blobs/" + Digest));
        Assert.Equal(ModelBytes, upload.Raw);

        JsonElement body = CreateBody(ollama);
        Assert.Equal("lab-test", body.GetProperty("model").GetString());
        Assert.Equal(Digest, body.GetProperty("files").GetProperty(FileName).GetString());
        Assert.Equal("{{ .Prompt }}", body.GetProperty("template").GetString());
        Assert.Equal("qwen3-coder", body.GetProperty("renderer").GetString());
        Assert.Equal("qwen3-coder", body.GetProperty("parser").GetString());
        Assert.Equal("You are a coder.", body.GetProperty("system").GetString());
        Assert.False(body.GetProperty("stream").GetBoolean());
        Assert.False(body.TryGetProperty("from", out _));

        JsonElement parameters = body.GetProperty("parameters");
        Assert.Equal(JsonValueKind.Number, parameters.GetProperty("temperature").ValueKind);
        Assert.Equal(4096, parameters.GetProperty("num_ctx").GetInt64());
        Assert.Equal(["<|im_end|>", "<|endoftext|>"], parameters.GetProperty("stop").EnumerateArray().Select(item => item.GetString()));

        Assert.Single(Store().List());
    }

    [Fact]
    public async Task A_file_the_hub_already_holds_is_not_uploaded_again()
    {
        var ollama = Ready();
        ollama.Replies[BlobHead] = (HttpStatusCode.OK, string.Empty);

        await Register(Registrar(ollama));

        Assert.Empty(ollama.CallsTo(HttpMethod.Post, "/api/blobs/" + Digest));
        Assert.Single(ollama.CallsTo(HttpMethod.Post, "/api/create"));
    }

    [Fact]
    public async Task A_create_sends_only_the_fields_the_stock_show_has()
    {
        var ollama = Ready("""{"template":"{{ .Prompt }}","parameters":"temperature 0.7","capabilities":["completion"]}""");

        ModelLabVariant variant = await Register(Registrar(ollama));

        JsonElement body = CreateBody(ollama);
        Assert.False(body.TryGetProperty("renderer", out _));
        Assert.False(body.TryGetProperty("parser", out _));
        Assert.False(body.TryGetProperty("system", out _));
        Assert.False(variant.ToolsSupported);
    }

    [Fact]
    public async Task A_stock_model_the_hub_lacks_is_refused_with_the_pull_message_and_nothing_is_sent()
    {
        var ollama = Ready();
        ollama.Replies[Show] = (HttpStatusCode.NotFound, """{"error":"model not found"}""");

        ModelLabException failure = await Assert.ThrowsAsync<ModelLabException>(() => Register(Registrar(ollama)));

        Assert.Equal(ModelLabFailure.NotFound, failure.Failure);
        Assert.Equal("Pull qwen3-coder:30b first, its chat template is needed.", failure.Message);
        Assert.Empty(ollama.CallsTo(HttpMethod.Head, "/api/blobs/" + Digest));
        Assert.Empty(ollama.CallsTo(HttpMethod.Post, "/api/create"));
    }

    [Fact]
    public async Task A_name_already_recorded_is_a_conflict()
    {
        var ollama = Ready();
        ModelLabRegistrar registrar = Registrar(ollama);
        await Register(registrar);

        ModelLabException failure = await Assert.ThrowsAsync<ModelLabException>(() => Register(registrar));

        Assert.Equal(ModelLabFailure.Conflict, failure.Failure);
        Assert.Single(ollama.CallsTo(HttpMethod.Post, "/api/create"));
    }

    [Fact]
    public async Task A_name_the_hub_already_has_is_a_conflict_and_nothing_is_created()
    {
        var ollama = Ready();
        ollama.Replies[Tags] = (HttpStatusCode.OK, """{"models":[{"name":"lab-test:latest"}]}""");

        ModelLabException failure = await Assert.ThrowsAsync<ModelLabException>(() => Register(Registrar(ollama)));

        Assert.Equal(ModelLabFailure.Conflict, failure.Failure);
        Assert.Empty(ollama.CallsTo(HttpMethod.Post, "/api/create"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(1024 * 1024 - 1)]
    [InlineData(1024 * 1024)]
    [InlineData(1024 * 1024 + 1)]
    [InlineData(3 * 1024 * 1024 + 7)]
    public async Task A_file_of_any_size_is_hashed_and_uploaded_byte_for_byte_under_its_own_digest(int size)
    {
        byte[] bytes = new byte[size];
        Random.Shared.NextBytes(bytes);
        string path = Path.Combine(_folder, $"sized-{size}.gguf");
        File.WriteAllBytes(path, bytes);
        string digest = "sha256:" + Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        ModelLabFakeOllama ollama = Ready();
        ollama.Replies["HEAD /api/blobs/" + digest] = (HttpStatusCode.NotFound, string.Empty);
        ollama.Replies["POST /api/blobs/" + digest] = (HttpStatusCode.Created, string.Empty);

        await Registrar(ollama).RegisterAsync("baseline", "test", path, Stock, CancellationToken.None);

        ModelLabFakeOllama.Call upload = Assert.Single(ollama.CallsTo(HttpMethod.Post, "/api/blobs/" + digest));
        Assert.Equal(bytes, upload.Raw);
        Assert.Equal(digest, CreateBody(ollama).GetProperty("files").GetProperty(Path.GetFileName(path)).GetString());
    }

    [Fact]
    public async Task A_stop_during_the_create_removes_the_model_it_may_have_made_and_records_nothing()
    {
        ModelLabFakeOllama ollama = Ready();
        ollama.CreateDelay = TimeSpan.FromMinutes(10);
        ModelLabRegistrar registrar = Registrar(ollama);
        using var stop = new CancellationTokenSource();

        // The stop comes once the create is in flight, however long the calls before it take on a busy machine.
        Task<ModelLabVariant> register = registrar.RegisterAsync("baseline", "test", _modelPath, Stock, stop.Token);
        await Task.WhenAny(ollama.CreateHeld.Task, register).WaitAsync(Bound);
        stop.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => register.WaitAsync(Bound));

        Assert.Single(ollama.CallsTo(HttpMethod.Post, "/api/create"));
        Assert.Single(ollama.CallsTo(HttpMethod.Delete, "/api/delete"));
        Assert.Empty(Store().List());
    }

    [Fact]
    public async Task An_unknown_kind_is_invalid_and_nothing_is_sent()
    {
        var ollama = Ready();

        ModelLabException failure = await Assert.ThrowsAsync<ModelLabException>(() => Register(Registrar(ollama), kind: "settings"));

        Assert.Equal(ModelLabFailure.Invalid, failure.Failure);
        Assert.Empty(ollama.Calls);
    }

    [Fact]
    public async Task A_path_that_is_not_an_existing_gguf_file_is_invalid_and_nothing_is_sent()
    {
        var ollama = Ready();
        string notGguf = Path.Combine(_folder, "tuned.bin");
        File.WriteAllBytes(notGguf, ModelBytes);
        ModelLabRegistrar registrar = Registrar(ollama);

        ModelLabException notFile = await Assert.ThrowsAsync<ModelLabException>(() =>
            registrar.RegisterAsync("baseline", "test", Path.Combine(_folder, "missing.gguf"), Stock, CancellationToken.None));
        ModelLabException wrongExtension = await Assert.ThrowsAsync<ModelLabException>(() =>
            registrar.RegisterAsync("baseline", "test", notGguf, Stock, CancellationToken.None));
        ModelLabException url = await Assert.ThrowsAsync<ModelLabException>(() =>
            registrar.RegisterAsync("baseline", "test", "http://example.test/tuned.gguf", Stock, CancellationToken.None));

        Assert.Equal(ModelLabFailure.Invalid, notFile.Failure);
        Assert.Equal(ModelLabFailure.Invalid, wrongExtension.Failure);
        Assert.Equal(ModelLabFailure.Invalid, url.Failure);
        Assert.Empty(ollama.Calls);
    }

    [Fact]
    public async Task A_hub_that_another_engine_serves_keeps_the_labs_models_in_its_local_ollama()
    {
        var ollama = Ready();
        ModelLabRegistrar registrar = Registrar(ollama, HubNode(api: "openai"));

        Assert.Equal(LocalOllama, registrar.OllamaRoot());
        ModelLabVariant variant = await Register(registrar);
        Assert.Equal(Hub, variant.Node);

        await registrar.DeleteAsync("test", CancellationToken.None);
        Assert.Single(ollama.CallsTo(HttpMethod.Delete, "/api/delete"));
        Assert.Empty(Store().List());
    }

    [Fact]
    public void A_hub_that_ollama_serves_is_reached_at_its_own_address() =>
        Assert.Equal(new Uri("http://hub.example.test:11434/"), Registrar(Ready()).OllamaRoot());

    [Fact]
    public async Task A_failed_upload_is_an_upstream_error_and_records_nothing()
    {
        var ollama = Ready();
        ollama.Replies[BlobPost] = (HttpStatusCode.BadRequest, """{"error":"digest mismatch"}""");
        ModelLabRegistrar registrar = Registrar(ollama);

        ModelLabException failure = await Assert.ThrowsAsync<ModelLabException>(() => Register(registrar));

        Assert.Equal(ModelLabFailure.Upstream, failure.Failure);
        Assert.Contains("digest mismatch", failure.Message);
        Assert.Empty(ollama.CallsTo(HttpMethod.Post, "/api/create"));
        Assert.Empty(Store().List());
    }

    [Fact]
    public async Task Delete_removes_the_model_and_its_record()
    {
        var ollama = Ready();
        ModelLabRegistrar registrar = Registrar(ollama);
        await Register(registrar);

        await registrar.DeleteAsync("test", CancellationToken.None);

        Assert.Equal("lab-test", JsonDocument.Parse(ollama.CallsTo(HttpMethod.Delete, "/api/delete").Single().Body).RootElement.GetProperty("model").GetString());
        Assert.Empty(Store().List());
    }

    [Fact]
    public async Task Delete_of_a_name_the_lab_did_not_record_is_not_found_and_sends_nothing()
    {
        var ollama = Ready();

        ModelLabException failure = await Assert.ThrowsAsync<ModelLabException>(() => Registrar(ollama).DeleteAsync("someone-else", CancellationToken.None));

        Assert.Equal(ModelLabFailure.NotFound, failure.Failure);
        Assert.Empty(ollama.Calls);
    }

    [Fact]
    public void Stock_parameters_are_typed_numbers_booleans_and_stop_lists()
    {
        var text = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["temperature"] = "0.7",
            ["num_ctx"] = "4096",
            ["flag"] = "true",
            ["label"] = "abc",
            ["stop"] = "<|im_end|>",
            ["repeat_penalty"] = "1.05",
        };

        Dictionary<string, object> typed = ModelLabRegistrar.TypedParameters(text);

        Assert.Equal(0.7, typed["temperature"]);
        Assert.Equal(4096L, typed["num_ctx"]);
        Assert.Equal(true, typed["flag"]);
        Assert.Equal("abc", typed["label"]);
        Assert.Equal(["<|im_end|>"], (string[])typed["stop"]);
        Assert.Equal(1.05, typed["repeat_penalty"]);
    }
}
