using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace AgentFleet.Tests;

public sealed class ModelLabServiceTests : IDisposable
{
    private const string Alpha = "alpha";
    private const string AlphaUrl = "http://alpha.example.test:11434/v1";
    private const string BaseModel = "qwen2.5:7b";
    private const string Tags = "GET /api/tags";
    private const string Show = "POST /api/show";
    private const string Create = "POST /api/create";
    private const string Delete = "DELETE /api/delete";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "model-lab-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private FleetOptions Options(params FleetNodeConfig[] nodes)
    {
        Directory.CreateDirectory(_folder);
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

    private ModelLabService Service(ModelLabFakeOllama ollama, params FleetNodeConfig[] nodes) =>
        new(Options(nodes.Length == 0 ? [Text(Alpha, AlphaUrl)] : nodes), Store(), TestHttpClientFactory.Shared(ollama));

    private ModelLabStore Store() => new(Path.Combine(_folder, "model-lab-variants.json"));

    private static FleetNodeConfig Text(string name, string url) => new(name, url, BaseModel, "test machine");

    private static Dictionary<string, JsonElement> Parameters(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;

    private static ModelLabVariantRequest Request(string name = "hot", string json = """{"temperature":0.2,"stop":["</s>"]}""", string? system = null, string node = Alpha) =>
        new(node, BaseModel, name, Parameters(json), system);

    private static ModelLabFakeOllama Healthy()
    {
        var ollama = new ModelLabFakeOllama();
        ollama.Replies[Tags] = (HttpStatusCode.OK, """{"models":[{"name":"qwen2.5:7b"}]}""");
        ollama.Replies[Show] = (HttpStatusCode.OK, """{"capabilities":["completion","tools"]}""");
        ollama.Replies[Create] = (HttpStatusCode.OK, """{"status":"success"}""");
        return ollama;
    }

    private static string CreateBody(ModelLabFakeOllama ollama) =>
        ollama.CallsTo(HttpMethod.Post, "/api/create").Single().Body;

    [Fact]
    public async Task Create_prefixes_the_name_types_the_parameters_and_records_the_variant()
    {
        var ollama = Healthy();
        ModelLabService service = Service(ollama);

        ModelLabVariant variant = await service.CreateAsync(Request("hot", system: "Be brief."), CancellationToken.None);

        Assert.Equal("lab-hot", variant.Name);
        Assert.Equal("settings", variant.Kind);
        Assert.Equal(Alpha, variant.Node);
        Assert.Equal(BaseModel, variant.BaseModel);
        Assert.True(variant.ToolsSupported);
        Assert.Equal("Be brief.", variant.System);

        using JsonDocument sent = JsonDocument.Parse(CreateBody(ollama));
        JsonElement body = sent.RootElement;
        Assert.Equal("lab-hot", body.GetProperty("model").GetString());
        Assert.Equal(BaseModel, body.GetProperty("from").GetString());
        Assert.Equal("Be brief.", body.GetProperty("system").GetString());
        Assert.False(body.GetProperty("stream").GetBoolean());
        Assert.Equal(JsonValueKind.Number, body.GetProperty("parameters").GetProperty("temperature").ValueKind);
        Assert.Equal(JsonValueKind.Array, body.GetProperty("parameters").GetProperty("stop").ValueKind);
        Assert.Single(service.Variants());
    }

    [Fact]
    public async Task A_name_the_machine_already_has_is_a_conflict_and_nothing_is_created()
    {
        var ollama = Healthy();
        ollama.Replies[Tags] = (HttpStatusCode.OK, """{"models":[{"name":"lab-hot:latest"}]}""");
        ModelLabService service = Service(ollama);

        ModelLabException failure = await Assert.ThrowsAsync<ModelLabException>(() => service.CreateAsync(Request("hot"), CancellationToken.None));

        Assert.Equal(ModelLabFailure.Conflict, failure.Failure);
        Assert.Empty(ollama.CallsTo(HttpMethod.Post, "/api/create"));
    }

    [Fact]
    public async Task A_base_model_the_machine_lacks_is_not_found_so_nothing_is_downloaded()
    {
        var ollama = Healthy();
        ollama.Replies[Tags] = (HttpStatusCode.OK, """{"models":[{"name":"other:7b"}]}""");
        ModelLabService service = Service(ollama);

        ModelLabException failure = await Assert.ThrowsAsync<ModelLabException>(() => service.CreateAsync(Request("hot"), CancellationToken.None));

        Assert.Equal(ModelLabFailure.NotFound, failure.Failure);
        Assert.Empty(ollama.CallsTo(HttpMethod.Post, "/api/create"));
    }

    [Fact]
    public async Task A_name_already_in_the_store_is_a_conflict()
    {
        ModelLabService service = Service(Healthy());
        await service.CreateAsync(Request("hot"), CancellationToken.None);

        ModelLabException failure = await Assert.ThrowsAsync<ModelLabException>(() => service.CreateAsync(Request("hot"), CancellationToken.None));

        Assert.Equal(ModelLabFailure.Conflict, failure.Failure);
    }

    [Theory]
    [InlineData("Hot")]
    [InlineData("")]
    [InlineData("hot tea")]
    [InlineData("lab-")]
    public async Task Names_outside_the_pattern_are_invalid(string name)
    {
        var ollama = Healthy();
        ModelLabService service = Service(ollama);

        ModelLabException failure = await Assert.ThrowsAsync<ModelLabException>(() => service.CreateAsync(Request(name), CancellationToken.None));

        Assert.Equal(ModelLabFailure.Invalid, failure.Failure);
        Assert.Empty(ollama.Calls);
    }

    [Theory]
    [InlineData("""{"system":"x"}""")]
    [InlineData("""{"top_k":1.5}""")]
    [InlineData("""{"temperature":9}""")]
    [InlineData("""{"not_a_setting":1}""")]
    public async Task Parameters_outside_the_settings_table_are_invalid(string json)
    {
        var ollama = Healthy();
        ModelLabService service = Service(ollama);

        ModelLabException failure = await Assert.ThrowsAsync<ModelLabException>(() => service.CreateAsync(Request(json: json), CancellationToken.None));

        Assert.Equal(ModelLabFailure.Invalid, failure.Failure);
        Assert.Empty(ollama.Calls);
    }

    [Fact]
    public async Task A_machine_that_is_not_a_text_ollama_node_is_not_found()
    {
        var ollama = Healthy();
        ModelLabService service = Service(ollama,
            Text(Alpha, AlphaUrl),
            new FleetNodeConfig("beta", "http://beta.example.test:11434/v1", "vision:7b", "vision", Vision: true),
            new FleetNodeConfig("gamma", "http://gamma.example.test:1234/v1", "m", "openai", Api: "openai"));

        Assert.Equal(["alpha"], service.Machines().Select(machine => machine.Node));
        ModelLabException unknown = await Assert.ThrowsAsync<ModelLabException>(() => service.CreateAsync(Request(node: "nobody"), CancellationToken.None));
        ModelLabException vision = await Assert.ThrowsAsync<ModelLabException>(() => service.CreateAsync(Request(node: "beta"), CancellationToken.None));
        ModelLabException openai = await Assert.ThrowsAsync<ModelLabException>(() => service.ModelsAsync("gamma", CancellationToken.None));

        Assert.Equal(ModelLabFailure.NotFound, unknown.Failure);
        Assert.Equal(ModelLabFailure.NotFound, vision.Failure);
        Assert.Equal(ModelLabFailure.NotFound, openai.Failure);
        Assert.Empty(ollama.Calls);
    }

    [Fact]
    public async Task An_ollama_failure_is_an_upstream_error_carrying_its_message()
    {
        var ollama = Healthy();
        ollama.Replies[Create] = (HttpStatusCode.InternalServerError, """{"error":"out of memory while loading"}""");
        ModelLabService service = Service(ollama);

        ModelLabException failure = await Assert.ThrowsAsync<ModelLabException>(() => service.CreateAsync(Request("hot"), CancellationToken.None));

        Assert.Equal(ModelLabFailure.Upstream, failure.Failure);
        Assert.Contains("out of memory while loading", failure.Message);
        Assert.Empty(service.Variants());
    }

    [Fact]
    public async Task Two_creates_of_one_name_at_once_make_one_variant_and_one_conflict()
    {
        var ollama = Healthy();
        ollama.CreateDelay = TimeSpan.FromMilliseconds(200);
        ModelLabService service = Service(ollama);

        async Task<string> Attempt()
        {
            try
            {
                await service.CreateAsync(Request("race"), CancellationToken.None);
                return "created";
            }
            catch (ModelLabException exception) when (exception.Failure == ModelLabFailure.Conflict)
            {
                return "conflict";
            }
        }

        string[] outcomes = await Task.WhenAll(Attempt(), Attempt());

        Assert.Equal(["conflict", "created"], outcomes.Order());
        Assert.Single(ollama.CallsTo(HttpMethod.Post, "/api/create"));
        Assert.Single(service.Variants());
    }

    [Fact]
    public async Task Base_shows_the_model_settings_with_the_settings_table()
    {
        var ollama = new ModelLabFakeOllama();
        ollama.Replies[Show] = (HttpStatusCode.OK,
            """{"system":"You are helpful.","parameters":"temperature 0.7\nstop \"<|im_start|>\"\nstop \"<|im_end|>\"","capabilities":["completion","tools"]}""");
        ModelLabService service = Service(ollama);

        ModelLabBase result = await service.BaseAsync(Alpha, BaseModel, CancellationToken.None);

        Assert.Equal("You are helpful.", result.System);
        Assert.Equal("0.7", result.Parameters["temperature"]);
        Assert.Equal(["<|im_start|>", "<|im_end|>"], (string[])result.Parameters["stop"]);
        Assert.Equal(["completion", "tools"], result.Capabilities);
        Assert.Equal(10, result.Settings.Count);
        Assert.True(result.Settings.Single(setting => setting.Name == "temperature").AffectsPlanRuns);
        Assert.False(result.Settings.Single(setting => setting.Name == "num_ctx").AffectsPlanRuns);
    }

    [Fact]
    public async Task A_base_model_the_machine_does_not_have_is_not_found()
    {
        var ollama = new ModelLabFakeOllama();
        ollama.Replies[Show] = (HttpStatusCode.NotFound, """{"error":"model not found"}""");
        ModelLabService service = Service(ollama);

        ModelLabException failure = await Assert.ThrowsAsync<ModelLabException>(() => service.BaseAsync(Alpha, BaseModel, CancellationToken.None));

        Assert.Equal(ModelLabFailure.NotFound, failure.Failure);
    }

    [Fact]
    public async Task Delete_removes_the_model_on_the_machine_and_the_record()
    {
        var ollama = Healthy();
        ModelLabService service = Service(ollama);
        ModelLabVariant variant = await service.CreateAsync(Request("hot"), CancellationToken.None);

        await service.DeleteAsync(variant.Id, CancellationToken.None);

        Assert.Equal("lab-hot", JsonDocument.Parse(ollama.CallsTo(HttpMethod.Delete, "/api/delete").Single().Body).RootElement.GetProperty("model").GetString());
        Assert.Empty(service.Variants());
    }

    [Fact]
    public async Task Delete_of_an_unknown_id_is_not_found()
    {
        ModelLabService service = Service(Healthy());

        ModelLabException failure = await Assert.ThrowsAsync<ModelLabException>(() => service.DeleteAsync("missing", CancellationToken.None));

        Assert.Equal(ModelLabFailure.NotFound, failure.Failure);
    }

    [Fact]
    public async Task Delete_keeps_the_record_when_ollama_fails()
    {
        var ollama = Healthy();
        ModelLabService service = Service(ollama);
        ModelLabVariant variant = await service.CreateAsync(Request("hot"), CancellationToken.None);
        ollama.Replies[Delete] = (HttpStatusCode.InternalServerError, """{"error":"disk busy"}""");

        ModelLabException failure = await Assert.ThrowsAsync<ModelLabException>(() => service.DeleteAsync(variant.Id, CancellationToken.None));

        Assert.Equal(ModelLabFailure.Upstream, failure.Failure);
        Assert.Single(service.Variants());
    }

    [Fact]
    public async Task Delete_removes_the_record_when_the_machine_no_longer_has_the_model()
    {
        var ollama = Healthy();
        ModelLabService service = Service(ollama);
        ModelLabVariant variant = await service.CreateAsync(Request("hot"), CancellationToken.None);
        ollama.Replies[Delete] = (HttpStatusCode.NotFound, """{"error":"model not found"}""");

        await service.DeleteAsync(variant.Id, CancellationToken.None);

        Assert.Empty(service.Variants());
    }

    [Fact]
    public async Task Delete_is_refused_when_the_variant_machine_is_no_longer_configured()
    {
        var ollama = Healthy();
        ModelLabVariant variant = await Service(ollama).CreateAsync(Request("hot"), CancellationToken.None);
        ModelLabService withoutAlpha = new(Options(Text("beta", "http://beta.example.test:11434/v1")), Store(), TestHttpClientFactory.Shared(ollama));

        ModelLabException failure = await Assert.ThrowsAsync<ModelLabException>(() => withoutAlpha.DeleteAsync(variant.Id, CancellationToken.None));

        Assert.Equal(ModelLabFailure.Conflict, failure.Failure);
        Assert.Single(withoutAlpha.Variants());
    }

    [Fact]
    public async Task Models_lists_what_the_machine_has()
    {
        ModelLabService service = Service(Healthy());

        IReadOnlyList<string> models = await service.ModelsAsync(Alpha, CancellationToken.None);

        Assert.Equal(["qwen2.5:7b"], models);
    }
}
