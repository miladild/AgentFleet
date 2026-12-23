namespace AgentFleet.Tests;

public sealed class EngineInstallServiceTests
{
    private readonly EngineInstallFixture _fixture = new();

    private async Task<EngineReport> ReportAsync(string engine) =>
        (await _fixture.Service.ListAsync(CancellationToken.None)).Machines.Single().Engines.Single(report => report.Id == engine);

    private Task<EngineInstallException> RefusedConfirmAsync(string machine, string engine, string action) =>
        Assert.ThrowsAsync<EngineInstallException>(() => _fixture.Service.ConfirmAsync(machine, engine, action, CancellationToken.None));

    [Fact]
    public async Task An_absent_engine_that_fits_can_be_installed()
    {
        EngineReport report = await ReportAsync("magnitude");

        Assert.Equal(("absent", "fits", true, false), (report.State, report.Fit, report.CanInstall, report.CanUninstall));
    }

    [Fact]
    public async Task Installs_are_off_unless_the_machine_allows_them()
    {
        _fixture.Config = EngineInstallFixture.With(EngineInstallFixture.Node(enabled: false));

        Assert.False((await ReportAsync("ollama")).CanInstall);
        Assert.Equal(403, (await RefusedConfirmAsync(EngineInstallFixture.Worker, "ollama", "install")).Status);
    }

    [Theory]
    [InlineData("other", "ollama", "install", 400)]
    [InlineData("worker", "https://example.invalid/x", "install", 400)]
    [InlineData("worker", "ollama", "run", 400)]
    [InlineData("worker", "junie", "install", 409)]
    [InlineData("worker", "ollama", "uninstall", 409)]
    public async Task A_request_outside_the_fixed_choices_is_refused(string machine, string engine, string action, int status) =>
        Assert.Equal(status, (await RefusedConfirmAsync(machine, engine, action)).Status);

    [Fact]
    public async Task An_engine_that_someone_else_installed_is_shown_and_left_alone()
    {
        _fixture.Shells.Facts += "\nfound.ollama=0.40.1";

        EngineReport report = await ReportAsync("ollama");

        Assert.Equal(("installed", "0.40.1", false, false), (report.State, report.Version, report.CanInstall, report.CanUninstall));
        Assert.Equal(409, (await RefusedConfirmAsync(EngineInstallFixture.Worker, "ollama", "uninstall")).Status);
    }

    [Fact]
    public async Task A_machine_that_cannot_be_checked_is_unknown_with_a_reason_that_hides_the_details()
    {
        _fixture.Shells.OpenFailure = new InvalidOperationException("account secret-name refused");

        EngineReport report = await ReportAsync("strata");

        Assert.Equal(("unknown", "unknown", false), (report.State, report.Fit, report.CanInstall));
        Assert.DoesNotContain("secret-name", report.Reason, StringComparison.Ordinal);
        Assert.NotEmpty(report.ManualSteps);
    }

    [Fact]
    public async Task A_configured_engine_that_was_not_found_is_unknown_not_absent()
    {
        _fixture.Config = EngineInstallFixture.With(EngineInstallFixture.Node(api: "strata"));

        Assert.Equal("unknown", (await ReportAsync("strata")).State);
    }

    [Fact]
    public void Entries_of_one_computer_are_one_machine_named_after_the_entry_that_allows_installs()
    {
        IReadOnlyList<EngineMachine> machines = EngineMachine.From(
            EngineInstallFixture.With(
                EngineInstallFixture.Node(enabled: false, name: "first"),
                EngineInstallFixture.Node(name: "second", url: "http://192.0.2.10:11434/v1"),
                EngineInstallFixture.Node(name: "third", url: "http://192.0.2.11:11434/v1")),
            uri => uri.IsLoopback);

        Assert.Equal(["second", "third"], machines.Select(machine => machine.Name));
        Assert.Equal(2, machines[0].Nodes.Count);
    }

    [Theory]
    [InlineData("strata", 3)]
    [InlineData("magnitude", 1)]
    [InlineData("ollama", 1)]
    public async Task An_install_copies_every_pinned_file_and_runs_the_fixed_scripts_in_order(string engine, int files)
    {
        EngineJobStatus job = await _fixture.EndOfAsync(await _fixture.StartAsync(engine));

        EngineScripts scripts = EngineScripts.For(windows: false);
        EnginePackage package = EngineCatalogue.PackageFor(engine, windows: false, EngineFacts.Parse(false, EngineInstallFixture.FakeShells.GoodLinux).Gpu)!;
        Assert.Equal("done", job.State);
        Assert.Equal([scripts.Prepare(engine), .. scripts.Install(package).Select(step => step.Script)], _fixture.Shells.Scripts);
        Assert.Equal(files, _fixture.Shells.Sent.Count);
        Assert.All(_fixture.Shells.Sent, path => Assert.StartsWith($".local/share/agent-fleet/engines/{engine}/download/", path, StringComparison.Ordinal));
        Assert.All(_fixture.Downloaded, folder => Assert.False(Directory.Exists(folder)));
        Assert.False(_fixture.Service.IsWorking);
    }

    [Fact]
    public async Task A_failed_step_clears_the_unfinished_install_and_shows_the_machines_reason()
    {
        _fixture.Shells.Respond = script => script.Contains("sha256sum", StringComparison.Ordinal)
            ? new RemoteResult(1, "noise\nThe SHA-256 is wrong", string.Empty)
            : new RemoteResult(0, string.Empty, string.Empty);

        EngineJobStatus job = await _fixture.EndOfAsync(await _fixture.StartAsync("ollama"));

        Assert.Equal("failed", job.State);
        Assert.EndsWith("The SHA-256 is wrong", job.Message, StringComparison.Ordinal);
        Assert.Equal(EngineScripts.For(windows: false).ClearUnfinished("ollama"), _fixture.Shells.Scripts[^1]);
    }

    [Fact]
    public async Task A_failed_download_never_touches_the_machine()
    {
        _fixture.OnDownload = (_, _) => throw new EngineInstallException("The SHA-256 is not the pinned one.");

        EngineJobStatus job = await _fixture.EndOfAsync(await _fixture.StartAsync("ollama"));

        Assert.Equal(("failed", "The SHA-256 is not the pinned one."), (job.State, job.Message));
        Assert.Empty(_fixture.Shells.Scripts);
    }

    [Fact]
    public async Task A_running_job_blocks_the_next_one_shows_its_size_and_can_be_cancelled()
    {
        var downloading = new TaskCompletionSource();
        _fixture.OnDownload = async (_, cancellationToken) =>
        {
            downloading.SetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
        };
        string id = await _fixture.StartAsync("ollama");
        await downloading.Task;

        EngineJobStatus running = _fixture.Service.Jobs().Single();
        EngineInstallException second = await RefusedConfirmAsync(EngineInstallFixture.Worker, "magnitude", "install");
        bool working = _fixture.Service.IsWorking;
        _fixture.Service.Cancel(id);
        EngineJobStatus ended = await _fixture.EndOfAsync(id);

        Assert.Equal(("running", "Downloading", 0L), (running.State, running.Stage, running.DoneBytes));
        Assert.True(running.TotalBytes > 1_000_000_000);
        Assert.Equal(409, second.Status);
        Assert.True(working);
        Assert.Equal("cancelled", ended.State);
        Assert.Empty(_fixture.Shells.Scripts);
    }

    [Fact]
    public async Task An_uninstall_needs_the_fleets_own_record_and_runs_one_script()
    {
        _fixture.Shells.Facts += "\nfleet.strata=installed 0.2.41";

        EngineJobStatus job = await _fixture.EndOfAsync(await _fixture.StartAsync("strata", EngineAction.Uninstall));

        Assert.Equal("done", job.State);
        Assert.Equal([EngineScripts.For(windows: false).Uninstall("strata")], _fixture.Shells.Scripts);
        Assert.Empty(_fixture.Downloaded);
    }

    [Fact]
    public async Task The_machine_is_checked_again_when_the_job_starts()
    {
        EngineConfirmation confirmation = await _fixture.Service.ConfirmAsync(EngineInstallFixture.Worker, "ollama", "install", CancellationToken.None);
        _fixture.Shells.Facts += "\nfound.ollama=0.40.1";

        EngineJobStatus job = await _fixture.EndOfAsync(_fixture.Service.Start(EngineInstallFixture.Worker, "ollama", "install", confirmation.Token));

        Assert.Equal(("failed", "Ollama is already installed there."), (job.State, job.Message));
        Assert.Empty(_fixture.Downloaded);
    }

    [Fact]
    public async Task A_confirmation_works_once_for_its_own_action_and_not_after_it_expired()
    {
        EngineInstallService service = _fixture.Service;
        async Task<string> TokenAsync() => (await service.ConfirmAsync(EngineInstallFixture.Worker, "ollama", "install", CancellationToken.None)).Token;
        int StatusOf(string engine, string? token) =>
            Assert.Throws<EngineInstallException>(() => service.Start(EngineInstallFixture.Worker, engine, "install", token)).Status;

        Assert.Equal(403, StatusOf("ollama", null));
        Assert.Equal(403, StatusOf("ollama", new string('0', 64)));

        string other = await TokenAsync();
        Assert.Equal(403, StatusOf("magnitude", other));
        Assert.Equal(403, StatusOf("ollama", other));

        string late = await TokenAsync();
        _fixture.Clock.Advance(TimeSpan.FromMinutes(3));
        Assert.Equal(403, StatusOf("ollama", late));

        string good = await TokenAsync();
        await _fixture.EndOfAsync(service.Start(EngineInstallFixture.Worker, "ollama", "install", good));
        Assert.Equal(403, StatusOf("ollama", good));
    }

    [Fact]
    public async Task Nothing_starts_while_a_plan_or_another_long_job_runs_or_the_plans_cannot_be_read()
    {
        EngineConfirmation confirmation = await _fixture.Service.ConfirmAsync(EngineInstallFixture.Worker, "ollama", "install", CancellationToken.None);
        _fixture.PlanRunning = () => true;
        Assert.Equal(409, Assert.Throws<EngineInstallException>(() => _fixture.Service.Start(EngineInstallFixture.Worker, "ollama", "install", confirmation.Token)).Status);
        Assert.False(_fixture.Service.IsWorking);
        Assert.Equal(409, (await RefusedConfirmAsync(EngineInstallFixture.Worker, "ollama", "install")).Status);

        _fixture.PlanRunning = () => throw new IOException("unreadable");
        Assert.Equal(409, (await RefusedConfirmAsync(EngineInstallFixture.Worker, "ollama", "install")).Status);

        _fixture.PlanRunning = () => false;
        _fixture.OtherJob = "A model comparison";
        Assert.StartsWith("A model comparison is running", (await RefusedConfirmAsync(EngineInstallFixture.Worker, "ollama", "install")).Message, StringComparison.Ordinal);
        Assert.Empty(_fixture.Service.Jobs());
    }

    [Fact]
    public void A_lab_job_does_not_start_while_an_engine_is_installed()
    {
        var gate = new LabJobGate();
        gate.Watch(LabJobGate.EngineInstall, () => true);

        Assert.Null(gate.TryAcquire(ModelLabTrainingService.JobKind));
        Assert.StartsWith("An engine install", gate.Refusal(), StringComparison.Ordinal);
    }
}
