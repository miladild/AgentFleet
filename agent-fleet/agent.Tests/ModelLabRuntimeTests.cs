namespace AgentFleet.Tests;

public sealed class ModelLabRuntimeTests : IDisposable
{
    private const string Manifest = """{"unsloth":"2026.12.9","unsloth_zoo":"2026.12.7","llama_cpp_tag":"b13258"}""";
    private const string Envs = "/home/tester/fleet-modellab/envs";
    private const string Venv = "/home/tester/fleet-modellab/venv/bin/python";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "model-lab-runtime-" + Guid.NewGuid().ToString("N"));

    public ModelLabRuntimeTests()
    {
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public void The_manifest_gives_the_three_pins()
    {
        ModelLabRuntimePins pins = ModelLabRuntimeManifest.Parse(Manifest);

        Assert.Equal(new ModelLabRuntimePins("2026.12.9", "2026.12.7", "b13258"), pins);
    }

    [Fact]
    public void The_shipped_manifest_holds_the_default_pins()
    {
        string? root = FindRepositoryRoot();

        Assert.NotNull(root);
        ModelLabRuntimePins? pins = ModelLabRuntimeManifest.ReadFolder(Path.Combine(root!, "scripts", "model-lab"));
        Assert.Equal(new ModelLabRuntimePins("2026.12.9", "2026.12.7", "b13258"), pins);
    }

    [Theory]
    [InlineData("""{"unsloth":"2026.12.9","unsloth_zoo":"2026.12.7"}""")]
    [InlineData("""{"unsloth":"2026/12.9","unsloth_zoo":"2026.12.7","llama_cpp_tag":"b13258"}""")]
    [InlineData("""{"unsloth":"2026.12.9","unsloth_zoo":"../x","llama_cpp_tag":"b13258"}""")]
    [InlineData("""{"unsloth":7,"unsloth_zoo":"2026.12.7","llama_cpp_tag":"b13258"}""")]
    [InlineData("""["2026.12.9"]""")]
    [InlineData("not json")]
    public void A_manifest_with_a_missing_or_unsafe_pin_is_refused(string json)
    {
        Assert.Throws<InvalidDataException>(() => ModelLabRuntimeManifest.Parse(json));
    }

    [Fact]
    public void A_folder_without_a_readable_manifest_gives_no_pins()
    {
        Assert.Null(ModelLabRuntimeManifest.ReadFolder(null));
        Assert.Null(ModelLabRuntimeManifest.ReadFolder(_folder));

        File.WriteAllText(Path.Combine(_folder, "runtime.json"), "not json");
        Assert.Null(ModelLabRuntimeManifest.ReadFolder(_folder));
    }

    [Fact]
    public void The_app_folder_copy_of_the_trainer_wins_over_the_source_checkout()
    {
        string app = Path.Combine(_folder, "app");
        string source = Path.Combine(_folder, "source");
        WriteTrainer(app);
        WriteTrainer(source);

        Assert.Equal(Path.Combine(app, "scripts", "model-lab"), ModelLabTrainerFiles.Resolve(app, source));
    }

    [Fact]
    public void A_dev_run_without_an_app_copy_uses_the_source_checkout()
    {
        string app = Path.Combine(_folder, "app");
        string source = Path.Combine(_folder, "source");
        Directory.CreateDirectory(app);
        WriteTrainer(source);

        Assert.Equal(Path.Combine(source, "scripts", "model-lab"), ModelLabTrainerFiles.Resolve(app, source));
    }

    [Fact]
    public void Without_either_copy_there_is_no_trainer_folder()
    {
        string app = Path.Combine(_folder, "app");
        Directory.CreateDirectory(app);

        Assert.Null(ModelLabTrainerFiles.Resolve(app, null));
        Assert.Null(ModelLabTrainerFiles.Resolve(app, Path.Combine(_folder, "source")));
    }

    [Fact]
    public async Task A_home_with_only_the_legacy_venv_is_ready_and_its_versions_are_unknown()
    {
        var wsl = new FakeLabWsl();

        ModelLabRuntimeStatus status = await Probe(wsl);

        Assert.Equal(ModelLabRuntimeStates.Ready, status.State);
        Assert.Equal(Venv, status.PythonWslPath);
        Assert.Null(status.UnslothVersion);
        Assert.Null(status.UnslothZooVersion);
        Assert.Null(status.LlamaCppTag);
        Assert.Null(status.PreviousVersion);
    }

    [Fact]
    public async Task A_current_link_with_its_record_gives_the_versions_and_the_previous_version()
    {
        var wsl = LinksTo(("current", "2026.12.9"), ("previous", "2026.11.1"));
        wsl.Files[Envs + "/2026.12.9/runtime.json"] = Manifest;

        ModelLabRuntimeStatus status = await Probe(wsl);

        Assert.Equal(ModelLabRuntimeStates.Ready, status.State);
        Assert.Equal("2026.12.9", status.UnslothVersion);
        Assert.Equal("2026.12.7", status.UnslothZooVersion);
        Assert.Equal("b13258", status.LlamaCppTag);
        Assert.Equal("2026.11.1", status.PreviousVersion);
        Assert.Equal(Envs + "/current/bin/python", status.PythonWslPath);
    }

    [Fact]
    public async Task A_current_link_without_a_record_names_only_its_version()
    {
        var wsl = LinksTo(("current", "2026.12.9"));

        ModelLabRuntimeStatus status = await Probe(wsl);

        Assert.Equal(ModelLabRuntimeStates.Ready, status.State);
        Assert.Equal("2026.12.9", status.UnslothVersion);
        Assert.Null(status.UnslothZooVersion);
        Assert.Null(status.LlamaCppTag);
    }

    [Fact]
    public async Task A_record_that_cannot_be_read_leaves_the_environment_ready_with_its_versions_unknown()
    {
        var wsl = LinksTo(("current", "2026.12.9"));
        wsl.Files[Envs + "/2026.12.9/runtime.json"] = "not json";

        ModelLabRuntimeStatus status = await Probe(wsl);

        Assert.Equal(ModelLabRuntimeStates.Ready, status.State);
        Assert.Equal("2026.12.9", status.UnslothVersion);
        Assert.Null(status.UnslothZooVersion);
    }

    [Fact]
    public async Task A_current_link_whose_python_cannot_run_is_broken_and_keeps_the_previous_version()
    {
        var wsl = LinksTo(("current", "2026.12.9"), ("previous", "2026.11.1"));
        wsl.PythonReady = false;

        ModelLabRuntimeStatus status = await Probe(wsl);

        Assert.Equal(ModelLabRuntimeStates.Broken, status.State);
        Assert.Equal("2026.11.1", status.PreviousVersion);
        Assert.Null(status.PythonWslPath);
    }

    [Fact]
    public async Task A_home_with_no_environment_is_missing()
    {
        var wsl = new FakeLabWsl { PythonReady = false };

        ModelLabRuntimeStatus status = await Probe(wsl);

        Assert.Equal(ModelLabRuntimeStates.Missing, status.State);
        Assert.Null(status.PythonWslPath);
        Assert.Null(status.UnslothVersion);
    }

    [Fact]
    public async Task A_link_name_that_is_not_a_version_is_not_taken_as_one()
    {
        var wsl = LinksTo(("current", "../../etc"));

        ModelLabRuntimeStatus status = await Probe(wsl);

        Assert.Equal(ModelLabRuntimeStates.Ready, status.State);
        Assert.Null(status.UnslothVersion);
        Assert.Equal(Envs + "/current/bin/python", status.PythonWslPath);
    }

    [Fact]
    public async Task A_previous_link_to_the_legacy_venv_names_it_venv_and_the_current_versions_stay_unknown()
    {
        var wsl = LinksTo(("current", "../venv"), ("previous", "2026.12.9"));

        ModelLabRuntimeStatus status = await Probe(wsl);

        Assert.Equal(ModelLabRuntimeStates.Ready, status.State);
        Assert.Null(status.UnslothVersion);
        Assert.Equal("2026.12.9", status.PreviousVersion);
        Assert.Equal(Envs + "/current/bin/python", status.PythonWslPath);

        ModelLabRuntimeStatus afterFirstUpdate = await Probe(LinksTo(("current", "2026.12.10"), ("previous", "../venv")));
        Assert.Equal("venv", afterFirstUpdate.PreviousVersion);
    }

    private static Task<ModelLabRuntimeStatus> Probe(FakeLabWsl wsl) =>
        new ModelLabRuntimeProbe(wsl, wsl).ProbeAsync("Ubuntu", FakeLabWsl.Home, CancellationToken.None);

    // A fake WSL whose symbolic links are the given name to target pairs, keyed by the lab's envs folder.
    private static FakeLabWsl LinksTo(params (string Name, string Target)[] links)
    {
        var wsl = new FakeLabWsl
        {
            Answer = arguments => arguments[0] == "readlink"
                && links.FirstOrDefault(link => arguments[1] == Envs + "/" + link.Name) is { Name: not null } found
                    ? new LabWslResult(0, found.Target + "\n")
                    : null,
        };
        return wsl;
    }

    private static void WriteTrainer(string root)
    {
        string folder = Path.Combine(root, "scripts", "model-lab");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "train.py"), "# stub\n");
    }

    private static string? FindRepositoryRoot()
    {
        for (string? folder = AppContext.BaseDirectory; folder is not null; folder = Path.GetDirectoryName(folder))
        {
            if (File.Exists(Path.Combine(folder, "scripts", "model-lab", "runtime.json"))) return folder;
        }

        return null;
    }
}
