using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;

namespace AgentFleet.Tests;

/// <summary>
/// Starting Junie Local's gateway on this computer. The program is found only in the install folder next to Junie Local's own
/// settings (the version its "current" file names, else the highest complete one), and is run with the arguments "control" and
/// "start" and nothing else. Only a Junie Local machine at an address on this computer and the port its settings name is ever
/// started, never while the gateway already answers, never twice within five minutes, and every outcome is a sentence that holds
/// no key, path or address. Everything runs against a scratch install folder with a fake program, gateway, clock and pause: no real
/// process is started and no real gateway is asked.
/// </summary>
[Collection(JunieEnvironment.Collection)]
public sealed class JunieLauncherTests : IDisposable
{
    private const string Key = "test-key-1";
    private const string ModelList = "{\"object\":\"list\",\"data\":[{\"id\":\"local-model-a\",\"object\":\"model\"}]}";

    private readonly ScratchFolder _install = new("fleet-junie-install-", ScratchTeardown.Tolerant);
    private readonly ScratchFolder _elsewhere = new("fleet-junie-elsewhere-", ScratchTeardown.Tolerant);
    private readonly JunieEnvironment _environment = new();

    public void Dispose()
    {
        _environment.Dispose();
        _elsewhere.Dispose();
        _install.Dispose();
    }

    // Junie Local's gateway as the start meets it: nothing listens until the test says it is up, and every request is recorded.
    private sealed class Gateway : HttpMessageHandler
    {
        private readonly object _gate = new();
        private int _refusals;

        /// <summary>How many questions fail to connect before the gateway answers; negative for never.</summary>
        public int RefusalsBeforeUp { get => _refusals; set => _refusals = value; }

        /// <summary>The status it answers with once it is up.</summary>
        public HttpStatusCode Answer { get; set; } = HttpStatusCode.OK;

        public List<(string Path, string? Authorization)> Seen { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                Seen.Add((request.RequestUri!.AbsolutePath, request.Headers.Authorization?.ToString()));
                if (_refusals != 0)
                {
                    _refusals = _refusals < 0 ? _refusals : _refusals - 1;
                    throw new HttpRequestException("No connection could be made to 192.0.2.10.");
                }
            }

            return Task.FromResult(TestDoubles.JsonReply(ModelList, Answer));
        }
    }

    // The start program as the launcher meets it: each run recorded, and it comes up the gateway the way the real one does.
    private sealed class StartProgram
    {
        public List<(string Program, IReadOnlyList<string> Arguments, string Folder, TimeSpan Timeout)> Runs { get; } = [];

        public QuickProcess.Result? Result { get; init; } = new(0, string.Empty, string.Empty, TimedOut: false);

        /// <summary>Held until the test lets it go, to keep one start under way.</summary>
        public TaskCompletionSource? Hold { get; init; }

        /// <summary>An error the run ends with that nothing expects.</summary>
        public Exception? Error { get; init; }

        /// <summary>What happens at the moment the program is run.</summary>
        public Action? OnRun { get; init; }

        public Task<QuickProcess.Result?> RunAsync(string program, IReadOnlyList<string> arguments, string folder, TimeSpan timeout, CancellationToken cancellationToken)
        {
            Runs.Add((program, arguments, folder, timeout));
            OnRun?.Invoke();
            return Error is not null ? Task.FromException<QuickProcess.Result?>(Error) : Hold is null ? Task.FromResult(Result) : Wait();

            async Task<QuickProcess.Result?> Wait()
            {
                await Hold.Task.WaitAsync(cancellationToken);
                return Result;
            }
        }
    }

    // One start as a test sets it up: the engine control with its fakes, the clock the pauses move, and the pauses it asked for.
    private sealed class Rig
    {
        public Rig(Gateway gateway, StartProgram program, GraphicsCardGuard? cardGuard = null, CancellationToken stopping = default)
        {
            Gateway = gateway;
            Program = program;
            Control = new EngineControl(new EngineControlSeams(
                () => new HttpClient(gateway, disposeHandler: false),
                (_, _, _, _) => Task.FromResult<QuickProcess.Result?>(null),
                () => null,
                TimeSpan.FromSeconds(5),
                TimeSpan.FromSeconds(5),
                program.RunAsync,
                (delay, _) =>
                {
                    Pauses.Add(delay);
                    Clock.Advance(delay);
                    return Pauses.Count > PausesBeforeHold ? HeldPause.Task : Task.CompletedTask;
                },
                Clock,
                cardGuard,
                Logger,
                stopping));
        }

        public Gateway Gateway { get; }

        public StartProgram Program { get; }

        public ManualClock Clock { get; } = new();

        public List<TimeSpan> Pauses { get; } = [];

        /// <summary>After this many pauses, the next one lasts until the test ends it.</summary>
        public int PausesBeforeHold { get; init; } = int.MaxValue;

        public TaskCompletionSource HeldPause { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public RecordingLogger Logger { get; } = new();

        public EngineControl Control { get; }
    }

    private static FleetNodeDefinition Node(string url = "http://127.0.0.1:19239/v1", string? api = NodeApi.Junie) =>
        new("hub", new Uri(url), "local-model-a", "test", FleetTiers.Standard, Vision: false, Fallback: true, Api: api);

    // Junie Local's own settings, in the scratch install folder, and the one the fleet reads.
    private string WriteSettings(string json = "{\"api_key\":\"" + Key + "\",\"port\":19239}")
    {
        string path = _install.WriteFile("server-config.json", json);
        _environment.UseSettingsFile(path);
        return path;
    }

    // A version the way Junie Local's install leaves it: the program in its folder, and the marker that says the install finished.
    private string Install(string version, bool program = true, bool marker = true)
    {
        string folder = _install.Combine("versions", version);
        Directory.CreateDirectory(folder);
        if (program)
        {
            File.WriteAllText(Path.Combine(folder, JunieLauncher.ProgramName), "not a real program");
        }

        if (marker)
        {
            File.WriteAllText(_install.Combine("versions", $".{version}.installed"), string.Empty);
        }

        return folder;
    }

    private void Current(string text) => _install.WriteFile("current", text);

    // A complete install of 0.4.6 that the fleet can start from, with its settings.
    private void InstalledAndSet()
    {
        WriteSettings();
        Install("0.4.6");
        Current("0.4.6\n");
    }

    private Rig NewRig(Gateway? gateway = null, StartProgram? program = null, GraphicsCardGuard? cardGuard = null) =>
        new(gateway ?? new Gateway { RefusalsBeforeUp = 1 }, program ?? new StartProgram(), cardGuard);

    // ---- finding the program ----

    [Fact]
    public void The_launcher_finds_the_version_the_current_file_names()
    {
        Install("0.4.6");
        string newer = Install("0.4.7");
        Current("0.4.6\r\n");

        JunieProgram? found = JunieLauncher.FindProgram(_install.Path);

        Assert.NotNull(found);
        Assert.Equal("0.4.6", found.Version);
        Assert.Equal(_install.Combine("versions", "0.4.6"), found.Folder);
        Assert.Equal(_install.Combine("versions", "0.4.6", JunieLauncher.ProgramName), found.Executable);
        Assert.NotEqual(newer, found.Folder);
    }

    [Theory]
    [InlineData("..\\..\\outside")]
    [InlineData("../0.4.6")]
    [InlineData("0.4.6/..")]
    [InlineData("0.4.6\\..\\0.4.6")]
    [InlineData("latest")]
    [InlineData("0.4.6 and more")]
    [InlineData("0.4.6\n0.4.7")]
    [InlineData("1.2.3.4.5")]
    [InlineData("12345.6")]
    [InlineData("-1.2")]
    [InlineData("0")]
    [InlineData(".4.6")]
    [InlineData("")]
    public void A_current_file_that_is_not_a_plain_version_or_leaves_the_versions_folder_is_refused(string text)
    {
        Install("0.4.6");
        Current(text);

        Assert.Null(JunieLauncher.FindProgram(_install.Path));
    }

    [Fact]
    public void A_current_file_longer_than_64_bytes_is_refused()
    {
        Install("0.4.6");
        Current("0.4.6" + new string(' ', 70));

        Assert.Null(JunieLauncher.FindProgram(_install.Path));
    }

    [Fact]
    public void A_current_file_written_with_a_byte_order_mark_still_names_its_version()
    {
        Install("0.4.6");
        File.WriteAllBytes(_install.Combine("current"), [0xEF, 0xBB, 0xBF, .. "0.4.6\n"u8.ToArray()]);

        Assert.Equal("0.4.6", JunieLauncher.FindProgram(_install.Path)?.Version);
    }

    [Fact]
    public void Without_a_current_file_the_highest_installed_version_is_used()
    {
        Install("0.3.0");
        Install("0.4.9");
        Install("0.4.10");
        Directory.CreateDirectory(_install.Combine("versions", "notes"));

        JunieProgram? found = JunieLauncher.FindProgram(_install.Path);

        // 0.4.10 is higher than 0.4.9 as a number, though not as text.
        Assert.Equal("0.4.10", found?.Version);
    }

    [Fact]
    public void A_version_without_its_installed_marker_or_program_is_not_used()
    {
        Install("0.4.6");
        Install("0.4.7", program: false);
        Install("0.5.0", marker: false);

        Assert.Equal("0.4.6", JunieLauncher.FindProgram(_install.Path)?.Version);

        // A current file that names an unfinished version is not a reason to run another one.
        Current("0.5.0");
        Assert.Null(JunieLauncher.FindProgram(_install.Path));
        Current("0.4.7");
        Assert.Null(JunieLauncher.FindProgram(_install.Path));
    }

    [Fact]
    public void An_install_folder_with_no_versions_gives_no_program()
    {
        Assert.Null(JunieLauncher.FindProgram(_install.Path));
        Assert.Null(JunieLauncher.FindProgram(_install.Combine("not-there")));
    }

    [Fact]
    public void A_version_folder_that_is_a_link_is_not_used()
    {
        string real = Path.Combine(_elsewhere.Path, "0.4.6");
        Directory.CreateDirectory(real);
        File.WriteAllText(Path.Combine(real, JunieLauncher.ProgramName), "not a real program");
        Directory.CreateDirectory(_install.Combine("versions"));
        File.WriteAllText(_install.Combine("versions", ".0.4.6.installed"), string.Empty);
        if (!TestLinks.CreateDirectoryLink(_install.Combine("versions", "0.4.6"), real)) return;

        Assert.Null(JunieLauncher.FindProgram(_install.Path));
    }

    [Fact]
    public void A_program_that_is_a_link_is_not_used()
    {
        string folder = Install("0.4.6", program: false);
        string real = _elsewhere.WriteFile("real-program", "not a real program");
        try
        {
            File.CreateSymbolicLink(Path.Combine(folder, JunieLauncher.ProgramName), real);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return;
        }

        Assert.Null(JunieLauncher.FindProgram(_install.Path));
    }

    [Fact]
    public void The_install_folder_is_the_folder_of_the_settings_file()
    {
        _environment.UseSettingsFile(Path.Combine(_install.Path, "server-config.json"));

        Assert.Equal(_install.Path, JunieLauncher.InstallRoot());
    }

    [Theory]
    [InlineData("server-config.json")]
    [InlineData("junie\\server-config.json")]
    public void A_settings_path_that_is_not_a_full_path_gives_no_install_folder(string path)
    {
        _environment.UseSettingsFile(path);

        Assert.Null(JunieLauncher.InstallRoot());
    }

    // ---- the gateway's port in the settings ----

    [Theory]
    [InlineData("{\"api_key\":\"test-key-1\",\"port\":19300}", 19300)]
    [InlineData("{\"api_key\":\"test-key-1\"}", JunieSettings.DefaultPort)]
    [InlineData("{\"port\":19300}", 19300)]
    [InlineData("{\"api_key\":\"\",\"port\":19300}", 19300)]
    [InlineData("{}", JunieSettings.DefaultPort)]
    public void The_gateway_port_is_the_one_the_settings_name_whether_or_not_they_hold_a_key(string json, int expected)
    {
        WriteSettings(json);

        Assert.Equal(expected, JunieSettings.GatewayPort());
    }

    [Theory]
    [InlineData("{\"api_key\":\"test-key-1\",\"port\":0}")]
    [InlineData("{\"api_key\":\"test-key-1\",\"port\":70000}")]
    [InlineData("{\"api_key\":\"test-key-1\",\"port\":\"19239\"}")]
    [InlineData("[1,2]")]
    [InlineData("not json")]
    public void A_port_that_is_not_valid_or_a_file_that_is_not_settings_gives_no_gateway_port(string json)
    {
        WriteSettings(json);

        Assert.Null(JunieSettings.GatewayPort());
    }

    [Fact]
    public void Without_a_settings_file_there_is_no_gateway_port()
    {
        _environment.UseSettingsFile(_install.Combine("not-there", "server-config.json"));

        Assert.Null(JunieSettings.GatewayPort());
    }

    // ---- starting it ----

    [Fact]
    public async Task The_program_is_started_with_control_start_and_nothing_else()
    {
        InstalledAndSet();
        Rig rig = NewRig();

        EngineStartResult result = await rig.Control.StartAsync(Node(), CancellationToken.None);

        Assert.Equal(EngineStartResult.Started, result.Outcome);
        (string program, IReadOnlyList<string> arguments, string folder, TimeSpan timeout) = Assert.Single(rig.Program.Runs);
        Assert.Equal(_install.Combine("versions", "0.4.6", JunieLauncher.ProgramName), program);
        Assert.Equal(["control", "start"], arguments);
        Assert.Equal(_install.Combine("versions", "0.4.6"), folder);
        Assert.Equal(TimeSpan.FromSeconds(60), timeout);
    }

    [Fact]
    public async Task A_start_is_refused_while_an_ollama_model_holds_the_graphics_card_and_runs_nothing()
    {
        InstalledAndSet();
        var ollama = new FakeCardOllama { WillUnload = false };
        ollama.Loaded.Add(("stuck-model:latest", 6 * FakeCardOllama.Gigabyte));
        Rig rig = NewRig(cardGuard: ollama.Guard());

        EngineStartResult result = await rig.Control.StartAsync(Node(), CancellationToken.None);

        Assert.Equal(EngineStartResult.Refused, result.Outcome);
        Assert.StartsWith("Did not start Junie Local for machine \"hub\": Ollama still holds graphics memory", result.Message, StringComparison.Ordinal);
        Assert.Contains("stuck-model:latest", result.Message, StringComparison.Ordinal);
        Assert.Empty(rig.Program.Runs);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_start_has_the_strata_beside_it_unload_first_and_is_refused_when_that_stays_busy(bool busy)
    {
        InstalledAndSet();
        var computer = new FakeCardComputer { StrataLoaded = true, BusyUnloads = busy ? int.MaxValue : 0 };
        Rig rig = NewRig(cardGuard: computer.Guard(Node(), FakeCardComputer.Strata("http://127.0.0.1:8080/v1")));

        EngineStartResult result = await rig.Control.StartAsync(Node(), CancellationToken.None);

        Assert.Equal(busy ? EngineStartResult.Refused : EngineStartResult.Started, result.Outcome);
        Assert.Equal(busy, computer.StrataLoaded);
        Assert.Equal(busy ? 0 : 1, rig.Program.Runs.Count);
    }

    [Fact]
    public async Task A_refused_start_does_not_use_up_the_five_minutes_so_it_can_be_tried_again_once_the_card_is_free()
    {
        InstalledAndSet();
        var ollama = new FakeCardOllama { WillUnload = false };
        ollama.Loaded.Add(("stuck-model:latest", 6 * FakeCardOllama.Gigabyte));
        // Nothing listens for the first question of each of the two starts.
        Rig rig = NewRig(new Gateway { RefusalsBeforeUp = 2 }, cardGuard: ollama.Guard());

        EngineStartResult refused = await rig.Control.StartAsync(Node(), CancellationToken.None);
        ollama.Loaded.Clear();
        EngineStartResult started = await rig.Control.StartAsync(Node(), CancellationToken.None);

        Assert.Equal(EngineStartResult.Refused, refused.Outcome);
        Assert.Equal(EngineStartResult.Started, started.Outcome);
        Assert.Single(rig.Program.Runs);
    }

    [Fact]
    public async Task A_start_first_unloads_the_ollama_models_from_the_card_and_then_runs_the_program()
    {
        InstalledAndSet();
        var ollama = new FakeCardOllama();
        ollama.Loaded.Add(("small-router:latest", 3 * FakeCardOllama.Gigabyte));
        Rig rig = NewRig(cardGuard: ollama.Guard());

        EngineStartResult result = await rig.Control.StartAsync(Node(), CancellationToken.None);

        Assert.Equal(EngineStartResult.Started, result.Outcome);
        Assert.Equal(["small-router:latest keep_alive 0"], ollama.Unloads);
        Assert.Single(rig.Program.Runs);
    }

    [Fact]
    public async Task A_start_without_an_ollama_running_beside_it_goes_ahead()
    {
        InstalledAndSet();
        var ollama = new FakeCardOllama { Unreachable = true };
        Rig rig = NewRig(cardGuard: ollama.Guard());

        EngineStartResult result = await rig.Control.StartAsync(Node(), CancellationToken.None);

        Assert.Equal(EngineStartResult.Started, result.Outcome);
        Assert.Single(rig.Program.Runs);
    }

    [Fact]
    public async Task A_gateway_that_already_answers_is_not_started_and_the_ollama_beside_it_is_not_asked()
    {
        InstalledAndSet();
        var ollama = new FakeCardOllama { WillUnload = false };
        ollama.Loaded.Add(("stuck-model:latest", 6 * FakeCardOllama.Gigabyte));
        Rig rig = NewRig(new Gateway(), cardGuard: ollama.Guard());

        EngineStartResult result = await rig.Control.StartAsync(Node(), CancellationToken.None);

        Assert.Equal(EngineStartResult.Refused, result.Outcome);
        Assert.Contains("already answers", result.Message, StringComparison.Ordinal);
        Assert.Equal(0, ollama.Reads);
    }

    [Fact]
    public async Task A_start_reports_success_once_the_gateway_lists_its_model()
    {
        InstalledAndSet();
        // Nothing listens when the start is asked for, nor for the first two questions after the program has finished.
        Rig rig = NewRig(new Gateway { RefusalsBeforeUp = 3 });

        EngineStartResult result = await rig.Control.StartAsync(Node(), CancellationToken.None);

        Assert.Equal(EngineStartResult.Started, result.Outcome);
        Assert.Equal("Started Junie Local for machine \"hub\": it answers and lists its model.", result.Message);
        Assert.Equal([TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2)], rig.Pauses);
        Assert.All(rig.Gateway.Seen, seen =>
        {
            Assert.Equal("/v1/models", seen.Path);
            Assert.Equal($"Bearer {Key}", seen.Authorization);
        });
        Assert.Equal(4, rig.Gateway.Seen.Count);
    }

    [Fact]
    public async Task A_start_whose_gateway_never_answers_reports_the_exit_code_only()
    {
        InstalledAndSet();
        var program = new StartProgram { Result = new(0, "Traceback in " + @"C:\Users\someone\junie", "key " + Key, TimedOut: false) };
        Rig rig = NewRig(new Gateway { RefusalsBeforeUp = -1 }, program);

        EngineStartResult result = await rig.Control.StartAsync(Node(), CancellationToken.None);

        Assert.Equal(EngineStartResult.Failed, result.Outcome);
        Assert.Equal(
            "Ran the start command of Junie Local for machine \"hub\" (exit code 0), but its gateway did not answer within 90 seconds. It may still be loading: check again in a minute.",
            result.Message);
        Assert.DoesNotContain("Traceback", result.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Key, result.Message, StringComparison.Ordinal);

        // About ninety seconds of questions, two seconds apart.
        Assert.InRange(rig.Pauses.Count, 44, 46);
        Assert.All(rig.Pauses, pause => Assert.Equal(TimeSpan.FromSeconds(2), pause));
    }

    [Fact]
    public async Task A_start_command_that_ends_with_an_error_reports_its_exit_code_and_asks_the_gateway_nothing_more()
    {
        InstalledAndSet();
        Rig rig = NewRig(new Gateway { RefusalsBeforeUp = -1 }, new StartProgram { Result = new(3, string.Empty, "secret text", TimedOut: false) });

        EngineStartResult result = await rig.Control.StartAsync(Node(), CancellationToken.None);

        Assert.Equal(EngineStartResult.Failed, result.Outcome);
        Assert.Equal("Could not start Junie Local for machine \"hub\": its start command ended with exit code 3.", result.Message);
        Assert.Empty(rig.Pauses);
        // Only the one question before the start asked whether it already answers.
        Assert.Single(rig.Gateway.Seen);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_start_command_that_fails_keeps_the_card_for_a_gateway_it_may_have_left_behind(bool timedOut)
    {
        InstalledAndSet();
        GraphicsCardGuard guard = new FakeCardComputer().Guard(Node(), FakeCardComputer.Strata(StrataHere));
        var program = new StartProgram { Result = new(timedOut ? -1 : 3, string.Empty, string.Empty, timedOut) };
        var rig = new Rig(new Gateway { RefusalsBeforeUp = -1 }, program, guard) { PausesBeforeHold = 0 };

        EngineStartResult result = await rig.Control.StartAsync(Node(), CancellationToken.None);

        Assert.Equal(EngineStartResult.Failed, result.Outcome);
        AssertKeptForJunie(await AskCardForStrataAsync(guard));

        rig.Gateway.RefusalsBeforeUp = 0;
        rig.HeldPause.SetResult();
        await Poll.UntilAsync(async () => (await AskCardForStrataAsync(guard)).Clear);
    }

    [Fact]
    public async Task A_start_command_that_does_not_finish_in_time_is_a_failure_that_says_so()
    {
        InstalledAndSet();
        Rig rig = NewRig(new Gateway { RefusalsBeforeUp = -1 }, new StartProgram { Result = new(-1, string.Empty, string.Empty, TimedOut: true) });

        EngineStartResult result = await rig.Control.StartAsync(Node(), CancellationToken.None);

        Assert.Equal(EngineStartResult.Failed, result.Outcome);
        Assert.Equal("Could not start Junie Local for machine \"hub\": its start command did not finish within 60 seconds.", result.Message);
    }

    [Fact]
    public async Task A_gateway_that_comes_up_but_refuses_the_key_counts_as_started_and_says_how_to_give_it_the_key()
    {
        InstalledAndSet();
        Rig rig = NewRig(new Gateway { RefusalsBeforeUp = 1, Answer = HttpStatusCode.Unauthorized });

        EngineStartResult result = await rig.Control.StartAsync(Node(), CancellationToken.None);

        Assert.Equal(EngineStartResult.Started, result.Outcome);
        Assert.StartsWith("Started Junie Local for machine \"hub\", but it refused the key (HTTP 401).", result.Message, StringComparison.Ordinal);
        Assert.Contains(NodeApi.JunieKeyVariable, result.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Key, result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_gateway_that_already_answers_is_not_started_again()
    {
        InstalledAndSet();
        Rig rig = NewRig(new Gateway());

        EngineStartResult result = await rig.Control.StartAsync(Node(), CancellationToken.None);

        Assert.Equal(EngineStartResult.Refused, result.Outcome);
        Assert.Equal("Did not start Junie Local for machine \"hub\": it already answers.", result.Message);
        Assert.Empty(rig.Program.Runs);
    }

    [Fact]
    public async Task A_second_start_within_five_minutes_runs_nothing()
    {
        InstalledAndSet();
        Rig rig = NewRig(new Gateway { RefusalsBeforeUp = -1 });

        EngineStartResult first = await rig.Control.StartAsync(Node(), CancellationToken.None);
        EngineStartResult second = await rig.Control.StartAsync(Node(), CancellationToken.None);

        // The first one failed: the limit counts every program that was run, not only those that worked.
        Assert.Equal(EngineStartResult.Failed, first.Outcome);
        Assert.Equal(EngineStartResult.Refused, second.Outcome);
        Assert.Equal("Did not start Junie Local for machine \"hub\": it was started less than five minutes ago. Wait a little, then try again.", second.Message);
        Assert.Single(rig.Program.Runs);

        rig.Clock.Advance(TimeSpan.FromMinutes(5));
        EngineStartResult third = await rig.Control.StartAsync(Node(), CancellationToken.None);

        Assert.Equal(EngineStartResult.Failed, third.Outcome);
        Assert.Equal(2, rig.Program.Runs.Count);
    }

    [Fact]
    public async Task A_program_that_could_not_be_started_at_all_does_not_hold_up_the_next_try()
    {
        InstalledAndSet();
        Rig rig = NewRig(new Gateway { RefusalsBeforeUp = -1 }, new StartProgram { Result = null });

        EngineStartResult first = await rig.Control.StartAsync(Node(), CancellationToken.None);
        EngineStartResult second = await rig.Control.StartAsync(Node(), CancellationToken.None);

        Assert.Equal("Could not start Junie Local for machine \"hub\": its program could not be started.", first.Message);
        Assert.Equal(EngineStartResult.Failed, second.Outcome);
        Assert.Equal(2, rig.Program.Runs.Count);
    }

    [Fact]
    public async Task A_start_that_is_under_way_blocks_another_one()
    {
        InstalledAndSet();
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Rig rig = NewRig(new Gateway { RefusalsBeforeUp = 1 }, new StartProgram { Hold = hold });

        Task<EngineStartResult> first = rig.Control.StartAsync(Node(), CancellationToken.None);
        EngineStartResult second = await rig.Control.StartAsync(Node(), CancellationToken.None);
        hold.SetResult();
        EngineStartResult finished = await first;

        Assert.Equal(EngineStartResult.Refused, second.Outcome);
        Assert.Equal("Did not start Junie Local for machine \"hub\": a start is already under way.", second.Message);
        Assert.Equal(EngineStartResult.Started, finished.Outcome);
        Assert.Single(rig.Program.Runs);
    }

    // ---- a start that nobody waits for any more ----

    private const string StrataHere = "http://127.0.0.1:8080/v1";

    // Asks for the card the way a request to the Strata on the same computer does, and lets go of it at once.
    private static async Task<CardVerdict> AskCardForStrataAsync(GraphicsCardGuard guard)
    {
        using CardLease lease = await guard.ForEngineAsync(new Uri(StrataHere), CancellationToken.None);
        return lease.Verdict;
    }

    private static void AssertKeptForJunie(CardVerdict verdict)
    {
        Assert.False(verdict.Clear);
        Assert.Contains("waiting for an answer from Junie Local", verdict.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_start_whose_caller_leaves_goes_on_and_keeps_the_card_and_the_start_until_it_has_ended()
    {
        InstalledAndSet();
        GraphicsCardGuard guard = new FakeCardComputer().Guard(Node(), FakeCardComputer.Strata(StrataHere));
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Rig rig = NewRig(program: new StartProgram { Hold = hold }, cardGuard: guard);
        using var caller = new CancellationTokenSource();
        var outcome = new TaskCompletionSource<EngineStartResult>(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<EngineStartResult> start = rig.Control.StartAsync(Node(), caller.Token, outcome.SetResult);
        await caller.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start);

        AssertKeptForJunie(await AskCardForStrataAsync(guard));
        EngineStartResult second = await rig.Control.StartAsync(Node(), CancellationToken.None);
        Assert.Contains("a start is already under way", second.Message, StringComparison.Ordinal);

        hold.SetResult();
        Assert.Equal(EngineStartResult.Started, (await outcome.Task.WaitAsync(TimeSpan.FromSeconds(10))).Outcome);
        Assert.True((await AskCardForStrataAsync(guard)).Clear);
        Assert.Single(rig.Program.Runs);
    }

    [Fact]
    public async Task A_caller_that_leaves_before_the_program_is_run_stops_the_start_and_lets_go_of_everything()
    {
        InstalledAndSet();
        using var caller = new CancellationTokenSource();
        var computer = new FakeCardComputer
        {
            UnloadReply = () =>
            {
                caller.Cancel();
                return TestDoubles.JsonReply("{\"status\":\"unloaded\",\"loaded\":false}");
            }
        };
        GraphicsCardGuard guard = computer.Guard(Node(), FakeCardComputer.Strata(StrataHere));
        Rig rig = NewRig(new Gateway { RefusalsBeforeUp = 2 }, cardGuard: guard);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.Control.StartAsync(Node(), caller.Token));

        Assert.Empty(rig.Program.Runs);
        Assert.True((await AskCardForStrataAsync(guard)).Clear);
        Assert.Equal(EngineStartResult.Started, (await rig.Control.StartAsync(Node(), CancellationToken.None)).Outcome);
    }

    [Fact]
    public async Task A_shutdown_ends_the_wait_at_once_and_says_that_the_program_was_left_running()
    {
        InstalledAndSet();
        using var stopping = new CancellationTokenSource();
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var rig = new Rig(new Gateway { RefusalsBeforeUp = -1 }, new StartProgram { Hold = hold }, stopping: stopping.Token);

        Task<EngineStartResult> start = rig.Control.StartAsync(Node(), CancellationToken.None);
        await stopping.CancelAsync();

        EngineStartResult result = await start.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(EngineStartResult.Failed, result.Outcome);
        Assert.Equal(
            "Stopped waiting for Junie Local for machine \"hub\", because the backend is shutting down. Its program was left running.",
            result.Message);
        Assert.Contains("the backend is shutting down", (await new Rig(new Gateway { RefusalsBeforeUp = -1 }, new StartProgram(), stopping: stopping.Token)
            .Control.StartAsync(Node(), CancellationToken.None)).Message, StringComparison.Ordinal);
        Assert.Empty(rig.Logger.Warnings);
    }

    [Fact]
    public async Task An_unexpected_error_of_a_start_is_logged_and_lets_go_of_the_card()
    {
        InstalledAndSet();
        GraphicsCardGuard guard = new FakeCardComputer().Guard(Node(), FakeCardComputer.Strata(StrataHere));
        Rig rig = NewRig(program: new StartProgram { Error = new InvalidOperationException("broken") }, cardGuard: guard);

        EngineStartResult result = await rig.Control.StartAsync(Node(), CancellationToken.None);

        Assert.Equal(EngineStartResult.Failed, result.Outcome);
        Assert.Single(rig.Logger.Warnings);
        Assert.True((await AskCardForStrataAsync(guard)).Clear);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_gateway_that_may_still_be_loading_keeps_the_card_until_it_answers_or_has_had_three_minutes_more(bool answers)
    {
        InstalledAndSet();
        GraphicsCardGuard guard = new FakeCardComputer().Guard(Node(), FakeCardComputer.Strata(StrataHere));
        // Ninety seconds are 45 pauses; the next one belongs to the wait for a late answer.
        var rig = new Rig(new Gateway { RefusalsBeforeUp = -1 }, new StartProgram(), guard) { PausesBeforeHold = 45 };

        EngineStartResult result = await rig.Control.StartAsync(Node(), CancellationToken.None);

        Assert.Contains("It may still be loading", result.Message, StringComparison.Ordinal);
        AssertKeptForJunie(await AskCardForStrataAsync(guard));

        if (answers)
        {
            rig.Gateway.RefusalsBeforeUp = 0;
        }
        else
        {
            rig.Clock.Advance(TimeSpan.FromMinutes(3));
        }

        rig.HeldPause.SetResult();
        await Poll.UntilAsync(async () => (await AskCardForStrataAsync(guard)).Clear);
        Assert.Equal(46, rig.Pauses.Count);
    }

    // ---- a backend that stops while it starts the engine ----

    // One backend process: its guard, with the reservation file that every process on the computer shares.
    private GraphicsCardGuard GuardWithReservations(CardReservationFile reservations)
    {
        var computer = new FakeCardComputer { JunieDown = SocketError.ConnectionRefused };
        var guard = new GraphicsCardGuard(() => new HttpClient(computer, disposeHandler: false), pause: (_, _) => Task.CompletedTask) { Reservations = reservations };
        guard.UseMachines([Node(), FakeCardComputer.Strata(StrataHere)]);
        return guard;
    }

    private CardReservationFile NewReservations(ILogger? logger = null) => new(_elsewhere.Combine("card.starting.json")) { Logger = logger };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_backend_that_stops_during_a_start_leaves_the_card_kept_for_the_next_one(bool waitsForLateAnswer)
    {
        InstalledAndSet();
        using var stopping = new CancellationTokenSource();
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var program = new StartProgram { Hold = waitsForLateAnswer ? null : hold };
        var rig = new Rig(new Gateway { RefusalsBeforeUp = -1 }, program, GuardWithReservations(NewReservations()), stopping.Token) { PausesBeforeHold = 45 };

        Task<EngineStartResult> start = rig.Control.StartAsync(Node(), CancellationToken.None);
        if (waitsForLateAnswer)
        {
            await start;
        }

        await stopping.CancelAsync();
        rig.HeldPause.TrySetCanceled(stopping.Token);
        await start;

        CardVerdict verdict = await AskCardForStrataAsync(GuardWithReservations(NewReservations()));
        Assert.False(verdict.Clear);
        Assert.Contains("Junie Local on port 19239", verdict.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_backend_that_is_ended_at_once_has_kept_the_card_before_the_program_is_run()
    {
        InstalledAndSet();
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Rig rig = NewRig(program: new StartProgram { Hold = hold }, cardGuard: GuardWithReservations(NewReservations()));

        Task<EngineStartResult> start = rig.Control.StartAsync(Node(), CancellationToken.None);

        // Nothing the first process does later counts here: it might have crashed at this point.
        Assert.Single(rig.Program.Runs);
        Assert.False((await AskCardForStrataAsync(GuardWithReservations(NewReservations()))).Clear);

        hold.SetResult();
        Assert.Equal(EngineStartResult.Started, (await start).Outcome);
        Assert.Null(NewReservations().Find());
    }

    [Theory]
    [InlineData("answers")]
    [InlineData("not run")]
    [InlineData("error")]
    [InlineData("late time over")]
    public async Task A_start_that_has_ended_keeps_the_card_for_no_later_process(string end)
    {
        InstalledAndSet();
        CardReservation? duringStart = null;
        var program = new StartProgram
        {
            Result = end == "not run" ? null : new(0, string.Empty, string.Empty, TimedOut: false),
            Error = end == "error" ? new InvalidOperationException("broken") : null,
            OnRun = () => duringStart = NewReservations().Find()
        };
        Rig rig = NewRig(new Gateway { RefusalsBeforeUp = end == "answers" ? 2 : -1 }, program, GuardWithReservations(NewReservations()));

        await rig.Control.StartAsync(Node(), CancellationToken.None);

        Assert.NotNull(duringStart);
        await Poll.UntilAsync(() => Task.FromResult(NewReservations().Find() is null));
        Assert.Empty(Directory.GetFiles(_elsewhere.Path));
    }

    [Fact]
    public async Task A_reservation_that_cannot_be_written_is_logged_and_does_not_stop_the_start()
    {
        InstalledAndSet();
        // A folder in the place of the file cannot be replaced by one.
        Directory.CreateDirectory(_elsewhere.Combine("card.starting.json"));
        var logger = new RecordingLogger();
        Rig rig = NewRig(cardGuard: GuardWithReservations(NewReservations(logger)));

        EngineStartResult result = await rig.Control.StartAsync(Node(), CancellationToken.None);

        Assert.Equal(EngineStartResult.Started, result.Outcome);
        string warning = Assert.Single(logger.Warnings);
        Assert.Contains("Junie Local", warning, StringComparison.Ordinal);
        Assert.DoesNotContain(_elsewhere.Path, warning, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("http://worker-a.example.test:19239/v1")]
    [InlineData("http://192.0.2.10:19239/v1")]
    [InlineData("https://worker-a.example.test/v1")]
    public async Task A_junie_machine_not_on_this_computer_is_never_started(string url)
    {
        InstalledAndSet();
        Rig rig = NewRig();

        EngineStartResult result = await rig.Control.StartAsync(Node(url), CancellationToken.None);

        Assert.Equal(EngineStartResult.Refused, result.Outcome);
        Assert.Equal(
            "Did not start Junie Local for machine \"hub\": the fleet starts it only for an address on this computer (127.0.0.1 or localhost).",
            result.Message);
        Assert.Empty(rig.Program.Runs);
        Assert.Empty(rig.Gateway.Seen);
    }

    [Theory]
    [InlineData("http://127.0.0.1:8080/v1")]
    [InlineData("http://127.0.0.1/v1")]
    [InlineData("http://localhost:19240/v1")]
    public async Task A_junie_machine_not_on_the_settings_port_is_never_started(string url)
    {
        InstalledAndSet();
        Rig rig = NewRig();

        EngineStartResult result = await rig.Control.StartAsync(Node(url), CancellationToken.None);

        Assert.Equal(EngineStartResult.Refused, result.Outcome);
        Assert.Equal(
            "Did not start Junie Local for machine \"hub\": the machine's port is not the one Junie Local's own settings name for its gateway.",
            result.Message);
        Assert.Empty(rig.Program.Runs);
        Assert.Empty(rig.Gateway.Seen);
    }

    [Fact]
    public async Task A_machine_on_this_computer_by_its_name_localhost_at_the_settings_port_is_started()
    {
        InstalledAndSet();
        Rig rig = NewRig();

        EngineStartResult result = await rig.Control.StartAsync(Node("http://localhost:19239/v1"), CancellationToken.None);

        Assert.Equal(EngineStartResult.Started, result.Outcome);
        Assert.Single(rig.Program.Runs);
    }

    [Fact]
    public async Task Without_readable_settings_nothing_is_started()
    {
        Install("0.4.6");
        Current("0.4.6");
        Rig rig = NewRig();

        EngineStartResult result = await rig.Control.StartAsync(Node(), CancellationToken.None);

        Assert.Equal(EngineStartResult.Refused, result.Outcome);
        Assert.Equal(
            "Did not start Junie Local for machine \"hub\": Junie Local's own settings could not be read, so the fleet cannot tell where its gateway listens.",
            result.Message);
        Assert.Empty(rig.Program.Runs);
    }

    [Fact]
    public async Task An_install_that_is_not_there_or_not_finished_is_never_started()
    {
        WriteSettings();
        Install("0.4.6", marker: false);
        Rig rig = NewRig();

        EngineStartResult result = await rig.Control.StartAsync(Node(), CancellationToken.None);

        Assert.Equal(EngineStartResult.Refused, result.Outcome);
        Assert.Equal(
            "Did not start Junie Local for machine \"hub\": Junie Local's program was not found next to its own settings, or its install is not finished.",
            result.Message);
        Assert.Empty(rig.Program.Runs);
        Assert.False(rig.Control.Describe(Node()).CanStart);
    }

    [Theory]
    [InlineData(null, "Ollama")]
    [InlineData(NodeApi.Magnitude, "Magnitude")]
    [InlineData(NodeApi.OpenAi, "the OpenAI-compatible server")]
    public async Task An_engine_other_than_Junie_Local_is_not_started_and_not_asked(string? api, string label)
    {
        InstalledAndSet();
        Rig rig = NewRig();
        FleetNodeDefinition node = Node("http://127.0.0.1:19239/v1", api);

        EngineStartResult result = await rig.Control.StartAsync(node, CancellationToken.None);

        Assert.Equal(EngineStartResult.Refused, result.Outcome);
        Assert.Equal($"Did not start {label} for machine \"hub\": the fleet has no way to start it.", result.Message);
        Assert.Empty(rig.Program.Runs);
        Assert.Empty(rig.Gateway.Seen);
        Assert.Equal(EngineStartInfo.None, rig.Control.Describe(node));
        Assert.False(await rig.Control.AnswersAsync(node, CancellationToken.None));
    }

    [Fact]
    public async Task A_machine_turned_off_by_its_setting_is_not_started()
    {
        InstalledAndSet();
        Rig rig = NewRig();
        FleetNodeDefinition node = Node() with { Vision = true, VisionMode = NodeVisionMode.Off };

        EngineStartResult result = await rig.Control.StartAsync(node, CancellationToken.None);

        Assert.Equal(EngineStartResult.Refused, result.Outcome);
        Assert.Empty(rig.Program.Runs);
    }

    [Fact]
    public void What_the_fleet_can_start_is_read_from_files_only_and_names_the_version_and_no_path()
    {
        InstalledAndSet();
        Rig rig = NewRig();

        EngineStartInfo info = rig.Control.Describe(Node());

        Assert.Equal(new EngineStartInfo(true, "0.4.6"), info);
        Assert.Empty(rig.Gateway.Seen);
        Assert.Empty(rig.Program.Runs);
        Assert.DoesNotContain(_install.Path, info.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Whether_the_gateway_answers_is_asked_with_the_key_and_any_answer_counts()
    {
        InstalledAndSet();
        var gateway = new Gateway { Answer = HttpStatusCode.Unauthorized };
        Rig rig = NewRig(gateway);

        Assert.True(await rig.Control.AnswersAsync(Node(), CancellationToken.None));

        gateway.RefusalsBeforeUp = -1;
        Assert.False(await rig.Control.AnswersAsync(Node(), CancellationToken.None));
        Assert.Equal($"Bearer {Key}", gateway.Seen[0].Authorization);
    }

    [Fact]
    public async Task A_message_never_holds_the_key_a_path_or_the_address_of_another_computer()
    {
        InstalledAndSet();
        _environment.UseKey("test-key-from-the-environment");
        var outcomes = new List<EngineStartResult>();
        foreach ((string url, Gateway gateway, StartProgram program) in new (string, Gateway, StartProgram)[]
        {
            ("http://worker-a.example.test:19239/v1", new Gateway(), new StartProgram()),
            ("http://127.0.0.1:19239/v1", new Gateway { RefusalsBeforeUp = 1, Answer = HttpStatusCode.Forbidden }, new StartProgram()),
            ("http://127.0.0.1:19239/v1", new Gateway { RefusalsBeforeUp = -1 }, new StartProgram { Result = new(9, "out", "err", TimedOut: false) }),
            ("http://127.0.0.1:19239/v1", new Gateway { RefusalsBeforeUp = -1 }, new StartProgram { Result = new(-1, string.Empty, string.Empty, TimedOut: true) }),
            ("http://127.0.0.1:19239/v1", new Gateway { RefusalsBeforeUp = -1 }, new StartProgram { Result = null }),
        })
        {
            outcomes.Add(await NewRig(gateway, program).Control.StartAsync(Node(url), CancellationToken.None));
        }

        Assert.Equal(5, outcomes.Count);
        foreach (EngineStartResult outcome in outcomes)
        {
            Assert.DoesNotContain(Key, outcome.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("test-key-from-the-environment", outcome.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(_install.Path, outcome.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("junie-local", outcome.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("worker-a.example.test", outcome.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("192.0.2.10", outcome.Message, StringComparison.Ordinal);
        }
    }
}
