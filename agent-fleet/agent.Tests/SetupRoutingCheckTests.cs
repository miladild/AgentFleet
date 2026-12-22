using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

/// <summary>
/// What the setup checklist says about the routing model and about the graphics card beside a machine that runs on Junie Local or
/// Magnitude. The routing model of such a machine lives on the Ollama beside it, so that is the server asked (not the engine's own
/// gateway); a model Ollama lists whose weights file is gone is told apart from one that is there; Ollama not running beside such an
/// engine is said to be fine; and an Ollama model that holds graphics memory beside the engine is a warning with the way out.
/// Nothing reaches a real server, and the real model folder is never read.
/// </summary>
public sealed class SetupRoutingCheckTests : IDisposable
{
    private const string RoutingModel = "small-router:latest";
    private const string Weights = "application/vnd.ollama.image.model";

    private readonly ScratchFolder _directory = new("fleet-setup-routing-", ScratchTeardown.Tolerant);
    private readonly ScratchFolder _models = new("fleet-setup-models-", ScratchTeardown.Tolerant);

    public void Dispose()
    {
        _models.Dispose();
        _directory.Dispose();
    }

    private static FleetNodeConfig JunieHub => new("hub", "http://127.0.0.1:19239/v1", "local-model-a", "hub", "heavy", Fallback: true, Api: "junie");

    private static FleetNodeConfig OllamaHub => new("hub", "http://127.0.0.1:11434/v1", "m:latest", "hub", "heavy", Fallback: true);

    private static FleetNodeConfig Worker => new("fast", "http://worker-a.example.test:11434/v1", "m:latest", "worker", "standard");

    // The setup service over a saved config (the hub and one worker) and a stand-in Ollama, with the saved config it reads.
    private (FleetSetupService Service, FleetConfig Config) Service(FleetNodeConfig hub, FakeCardOllama ollama, bool withModelFolder = true)
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["FLEET_CONFIG_PATH"] = Path.Combine(_directory, "fleet.config.json") })
            .Build();
        var store = new FleetConfigStore(configuration);
        store.Save(store.Current with { TriageModel = RoutingModel, Nodes = [hub, Worker] });
        FleetOptions options = FleetOptions.Load(configuration, store);
        var health = new FleetHealthMonitor(options, TestHttpClientFactory.Shared(new HealthyNodeHandler()));
        var probes = new FleetSetupProbes(options, health, TestHttpClientFactory.Shared(ollama), withModelFolder ? () => _models.Path : null);
        var sandbox = new SandboxHolder(DockerSandboxOptions.Resolve(store.Current.Sandbox, configuration), NullLogger.Instance);
        return (new FleetSetupService(store, probes, sandbox, new FleetSetupModelSources(null, null, null, null)), store.Current);
    }

    // The routing model as Ollama leaves it on disk: its manifest and the files the manifest names.
    private void InstallRoutingModel(bool weights = true)
    {
        string weightsDigest = "sha256:" + new string('a', 64);
        string configDigest = "sha256:" + new string('c', 64);
        string manifest = $$"""
            {"schemaVersion":2,"config":{"mediaType":"application/vnd.docker.container.image.v1+json","digest":"{{configDigest}}","size":10},
             "layers":[{"mediaType":"{{Weights}}","digest":"{{weightsDigest}}","size":100}]}
            """;
        _models.WriteFile(Path.Combine("manifests", "registry.ollama.ai", "library", "small-router", "latest"), manifest);
        _models.WriteFile(Path.Combine("blobs", configDigest.Replace(':', '-')), "x");
        if (weights)
        {
            _models.WriteFile(Path.Combine("blobs", weightsDigest.Replace(':', '-')), "x");
        }
    }

    // ---- the routing model, from the facts ----

    private static FleetNodeDefinition Fallback(string? api, string address) =>
        new("hub", new Uri(address), "m", "hub", FleetTiers.Heavy, false, true, Api: api);

    private static readonly Uri OllamaBesideJunie = new("http://127.0.0.1:11434/v1");

    [Fact]
    public void A_listed_model_with_every_file_is_ready_and_beside_an_engine_it_is_said_to_run_on_the_processor()
    {
        SetupCheck check = FleetSetupService.TriageCheck(RoutingModel, Fallback("junie", "http://127.0.0.1:19239/v1"), OllamaBesideJunie, [RoutingModel], missing: [])!;

        Assert.Equal(SetupCheckStatus.Ok, check.Status);
        Assert.Contains("processor alone", check.Detail, StringComparison.Ordinal);
        Assert.Contains("Junie Local", check.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_listed_model_that_has_not_been_looked_at_on_disk_is_taken_as_ready()
    {
        SetupCheck check = FleetSetupService.TriageCheck(RoutingModel, Fallback(null, "http://127.0.0.1:11434/v1"), new Uri("http://127.0.0.1:11434/v1"), [RoutingModel], missing: null)!;

        Assert.Equal(SetupCheckStatus.Ok, check.Status);
        Assert.DoesNotContain("processor", check.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_listed_model_whose_weights_file_is_gone_fails_and_offers_to_download_it_again_from_the_server_that_lists_it()
    {
        SetupCheck check = FleetSetupService.TriageCheck(RoutingModel, Fallback("junie", "http://127.0.0.1:19239/v1"), OllamaBesideJunie, [RoutingModel],
            missing: [new MissingModelFile(Weights)])!;

        Assert.Equal(SetupCheckStatus.Fail, check.Status);
        Assert.Equal($"Routing model {RoutingModel} is listed but its files are incomplete", check.Title);
        Assert.Contains("weights file is not on disk", check.Detail, StringComparison.Ordinal);
        Assert.Equal($"ollama pull {RoutingModel}", check.Command);
        Assert.Equal("pull", check.Action?.Kind);
        Assert.Equal(OllamaBesideJunie.AbsoluteUri, check.Action?.Url);
    }

    [Fact]
    public void A_listed_model_that_lacks_smaller_files_says_how_many()
    {
        SetupCheck check = FleetSetupService.TriageCheck(RoutingModel, Fallback(null, "http://127.0.0.1:11434/v1"), new Uri("http://127.0.0.1:11434/v1"), [RoutingModel],
            missing: [new MissingModelFile("a"), new MissingModelFile("b")])!;

        Assert.Equal(SetupCheckStatus.Fail, check.Status);
        Assert.Contains("2 of its files are not on disk", check.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_model_that_is_not_listed_is_offered_for_download_on_the_ollama_beside_the_engine_not_on_the_gateway()
    {
        SetupCheck check = FleetSetupService.TriageCheck(RoutingModel, Fallback("junie", "http://127.0.0.1:19239/v1"), OllamaBesideJunie, ["other:latest"], missing: null)!;

        Assert.Equal(SetupCheckStatus.Fail, check.Status);
        Assert.Equal($"Routing model {RoutingModel} is not downloaded", check.Title);
        Assert.Equal(OllamaBesideJunie.AbsoluteUri, check.Action?.Url);
        Assert.Contains("beside Junie Local", check.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void No_ollama_beside_an_engine_is_said_to_be_fine_and_offers_no_download()
    {
        SetupCheck check = FleetSetupService.TriageCheck(RoutingModel, Fallback("junie", "http://127.0.0.1:19239/v1"), OllamaBesideJunie, installed: null, missing: null)!;

        Assert.Equal(SetupCheckStatus.Info, check.Status);
        Assert.Contains("Every message in a chat goes to hub", check.Detail, StringComparison.Ordinal);
        Assert.Contains("never use the routing model", check.Detail, StringComparison.Ordinal);
        Assert.Null(check.Action);
    }

    [Fact]
    public void No_answer_from_an_ollama_hub_is_left_to_the_machines_own_check()
    {
        Assert.Null(FleetSetupService.TriageCheck(RoutingModel, Fallback(null, "http://127.0.0.1:11434/v1"), new Uri("http://127.0.0.1:11434/v1"), installed: null, missing: null));
    }

    // ---- the routing model, as the service finds out ----

    [Fact]
    public async Task The_service_asks_the_ollama_beside_a_junie_hub_for_its_models_and_not_the_gateway()
    {
        var ollama = new FakeCardOllama();
        ollama.Installed.Add(RoutingModel);
        InstallRoutingModel();
        (FleetSetupService service, FleetConfig config) = Service(JunieHub, ollama);

        SetupCheck? check = await service.TriageCheckAsync(config, CancellationToken.None);

        Assert.Equal(SetupCheckStatus.Ok, check!.Status);
        Assert.All(ollama.Requested, uri => Assert.Equal(11434, uri.Port));
        Assert.Contains(ollama.Requested, uri => uri.AbsolutePath == "/api/tags");
    }

    [Fact]
    public async Task The_service_finds_a_listed_model_whose_weights_file_is_gone()
    {
        var ollama = new FakeCardOllama();
        ollama.Installed.Add(RoutingModel);
        InstallRoutingModel(weights: false);
        (FleetSetupService service, FleetConfig config) = Service(JunieHub, ollama);

        SetupCheck? check = await service.TriageCheckAsync(config, CancellationToken.None);

        Assert.Equal(SetupCheckStatus.Fail, check!.Status);
        Assert.Contains("weights file is not on disk", check.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_service_does_not_look_at_files_when_no_model_folder_is_given()
    {
        var ollama = new FakeCardOllama();
        ollama.Installed.Add(RoutingModel);
        InstallRoutingModel(weights: false);
        (FleetSetupService service, FleetConfig config) = Service(JunieHub, ollama, withModelFolder: false);

        SetupCheck? check = await service.TriageCheckAsync(config, CancellationToken.None);

        Assert.Equal(SetupCheckStatus.Ok, check!.Status);
    }

    [Fact]
    public async Task The_service_says_nothing_of_files_for_an_ollama_on_another_computer()
    {
        var ollama = new FakeCardOllama();
        ollama.Installed.Add(RoutingModel);
        InstallRoutingModel(weights: false);
        var remoteHub = new FleetNodeConfig("hub", "http://worker-b.example.test:11434/v1", "m:latest", "hub", "heavy", Fallback: true);
        (FleetSetupService service, FleetConfig config) = Service(remoteHub, ollama);

        SetupCheck? check = await service.TriageCheckAsync(config, CancellationToken.None);

        Assert.Equal(SetupCheckStatus.Ok, check!.Status);
    }

    [Fact]
    public async Task The_service_reports_no_ollama_beside_a_junie_hub_as_information()
    {
        var ollama = new FakeCardOllama { Unreachable = true };
        (FleetSetupService service, FleetConfig config) = Service(JunieHub, ollama);

        SetupCheck? check = await service.TriageCheckAsync(config, CancellationToken.None);

        Assert.Equal(SetupCheckStatus.Info, check!.Status);
    }

    // ---- Ollama itself ----

    [Fact]
    public void Ollama_not_running_is_only_information_when_this_computers_machines_run_on_an_engine()
    {
        SetupCheck check = FleetSetupService.OllamaCheck(up: false, version: null, anyLocal: false, engineHere: true, osFamily: "windows");

        Assert.Equal(SetupCheckStatus.Info, check.Status);
        Assert.Contains("optional", check.Detail, StringComparison.Ordinal);
        Assert.Contains("Junie Local or Magnitude", check.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Ollama_not_running_still_fails_when_a_machine_on_this_computer_runs_on_it()
    {
        SetupCheck check = FleetSetupService.OllamaCheck(up: false, version: null, anyLocal: true, engineHere: true, osFamily: "windows");

        Assert.Equal(SetupCheckStatus.Fail, check.Status);
        Assert.Contains("has to be running", check.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Ollama_not_running_with_every_machine_on_another_computer_is_information_as_before()
    {
        SetupCheck check = FleetSetupService.OllamaCheck(up: false, version: null, anyLocal: false, engineHere: false, osFamily: "windows");

        Assert.Equal(SetupCheckStatus.Info, check.Status);
        Assert.Equal("Not needed here: your machines are other computers.", check.Detail);
    }

    [Fact]
    public void Ollama_running_beside_an_engine_is_fine_and_is_said_to_hold_only_the_routing_model_on_the_processor()
    {
        SetupCheck check = FleetSetupService.OllamaCheck(up: true, version: "0.9.0", anyLocal: false, engineHere: true, osFamily: "windows");

        Assert.Equal(SetupCheckStatus.Ok, check.Status);
        Assert.Contains("processor alone", check.Detail, StringComparison.Ordinal);
        Assert.Contains("unloads whatever Ollama holds on the graphics card", check.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Ollama_running_for_a_machine_that_uses_it_is_described_as_before()
    {
        SetupCheck check = FleetSetupService.OllamaCheck(up: true, version: "0.9.0", anyLocal: true, engineHere: true, osFamily: "windows");

        Assert.Equal("It runs the models. The fleet talks to it on port 11434.", check.Detail);
    }

    // ---- the graphics card ----

    [Fact]
    public void An_ollama_model_that_holds_graphics_memory_beside_an_engine_is_a_warning_with_the_way_out()
    {
        FleetNodeDefinition junie = Fallback("junie", "http://127.0.0.1:19239/v1");

        SetupCheck check = FleetSetupService.CardCheck(junie, [new OllamaApi.LoadedModel("big-model:latest", 6L * 1024 * 1024 * 1024)])!;

        Assert.Equal(SetupCheckStatus.Warn, check.Status);
        Assert.Equal("card:hub", check.Id);
        Assert.Contains("big-model:latest (6144 MiB)", check.Detail, StringComparison.Ordinal);
        Assert.Contains("freeze or restart the computer", check.Detail, StringComparison.Ordinal);
        Assert.Equal("ollama stop big-model:latest", check.Command);
    }

    [Fact]
    public void Models_on_the_processor_alone_and_an_ollama_that_did_not_answer_make_no_warning()
    {
        FleetNodeDefinition junie = Fallback("junie", "http://127.0.0.1:19239/v1");

        Assert.Null(FleetSetupService.CardCheck(junie, [new OllamaApi.LoadedModel("small:latest", 0)]));
        Assert.Null(FleetSetupService.CardCheck(junie, []));
        Assert.Null(FleetSetupService.CardCheck(junie, null));
    }

    [Fact]
    public async Task The_service_warns_when_the_ollama_beside_a_junie_hub_holds_graphics_memory()
    {
        var ollama = new FakeCardOllama();
        ollama.Loaded.Add(("big-model:latest", 6 * FakeCardOllama.Gigabyte));
        (FleetSetupService service, _) = Service(JunieHub, ollama);

        List<SetupCheck> checks = await service.CardChecksAsync(CancellationToken.None);

        SetupCheck warning = Assert.Single(checks);
        Assert.Equal(SetupCheckStatus.Warn, warning.Status);
        Assert.Empty(ollama.Unloads);
    }

    [Fact]
    public async Task The_service_is_silent_when_nothing_holds_the_card_or_the_ollama_is_off_or_the_hub_is_an_ollama_itself()
    {
        var clear = new FakeCardOllama();
        var off = new FakeCardOllama { Unreachable = true };
        var plain = new FakeCardOllama();
        plain.Loaded.Add(("big-model:latest", 6 * FakeCardOllama.Gigabyte));

        Assert.Empty(await Service(JunieHub, clear).Service.CardChecksAsync(CancellationToken.None));
        Assert.Empty(await Service(JunieHub, off).Service.CardChecksAsync(CancellationToken.None));
        Assert.Empty(await Service(OllamaHub, plain).Service.CardChecksAsync(CancellationToken.None));
        Assert.Equal(0, plain.Reads);
    }
}
