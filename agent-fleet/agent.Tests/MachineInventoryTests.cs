using System.Net;
using System.Text.Json;

namespace AgentFleet.Tests;

/// <summary>
/// The machines view: one entry per Ollama server (not per config entry), its installed models with the ones the fleet uses
/// marked, and its graphics card and memory read on this computer or over the machine's SSH workspace, cached, with time limits.
/// </summary>
public sealed class MachineInventoryTests
{
    private const string HostKey = "SHA256:abcdefghijklmnopqrstuvwxyz0123456789ABCDEFG";

    private static readonly FleetWorkerWorkspaceConfig LinuxWorkspace =
        new("worker-b.example.test", "fleetworker", "C:/keys/worker-b", HostKey, "/home/fleetworker/work", "linux");

    private static readonly FleetWorkerWorkspaceConfig WindowsWorkspace =
        new("worker-a.example.test", "fleetworker", "C:/keys/worker-a", HostKey, "C:/work", "windows");

    private static FleetNodeDefinition Node(
        string name, string host, string model, bool vision = false, bool fallback = false,
        FleetWorkerWorkspaceConfig? workspace = null, string visionMode = NodeVisionMode.OnDemand, string? api = null) =>
        new(name, new Uri($"http://{host}:11434/v1"), model, "test", vision ? null : FleetTiers.Standard, vision, fallback,
            Api: api, Workspace: workspace, VisionMode: visionMode);

    private static string Tags(params (string Name, long Size)[] models) => JsonSerializer.Serialize(new
    {
        models = models.Select(model => new
        {
            name = model.Name,
            model = model.Name,
            size = model.Size,
            details = new { family = "qwen3", parameter_size = "30.5B", quantization_level = "Q4_K_M" }
        })
    });

    private static MachineInventory Inventory(
        IReadOnlyList<FleetNodeDefinition> nodes,
        Func<HttpRequestMessage, Task<HttpResponseMessage>> ollama,
        FakeShells? shells = null,
        Func<CancellationToken, Task<MachineHardware>>? thisComputer = null,
        TimeProvider? time = null,
        MachineInventoryLimits? limits = null) =>
        new(
            new MachineInventorySeams(
                () => nodes,
                TestHttpClientFactory.Shared(new AsyncReplyHandler(ollama)),
                "model-list",
                shells ?? new FakeShells(),
                thisComputer ?? (_ => Task.FromResult(MachineHardware.Known("this-computer", "windows", [new GpuCard("Local card", 16)], 64, DateTimeOffset.UnixEpoch))),
                root => root.Host == "127.0.0.1",
                time ?? TimeProvider.System),
            limits ?? new MachineInventoryLimits(
                TagsTimeout: TimeSpan.FromSeconds(2),
                HardwareWait: TimeSpan.FromSeconds(2),
                HardwareLimit: TimeSpan.FromSeconds(5),
                KnownFor: TimeSpan.FromMinutes(30),
                FailedFor: TimeSpan.FromMinutes(2)));

    private static Func<HttpRequestMessage, Task<HttpResponseMessage>> Answer(Func<string, string?> tagsByHost) => request =>
    {
        string? body = request.RequestUri!.AbsolutePath == "/api/tags" ? tagsByHost(request.RequestUri.Host) : null;
        return Task.FromResult(body is null
            ? new HttpResponseMessage(HttpStatusCode.NotFound)
            : ReplyHandler.Response(body));
    };

    [Fact]
    public async Task Config_entries_that_share_one_server_are_one_machine_and_it_is_asked_once()
    {
        int calls = 0;
        FleetNodeDefinition[] nodes =
        [
            Node("hub", "127.0.0.1", "big:30b", fallback: true),
            Node("worker", "worker-a.example.test", "mid:14b", workspace: WindowsWorkspace),
            Node("eyes", "worker-a.example.test", "see:7b", vision: true)
        ];
        MachineInventory inventory = Inventory(nodes, request =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult(ReplyHandler.Response(Tags(("mid:14b", 9_000_000_000))));
        }, new FakeShells { Linux = false });

        MachineInventoryView view = await inventory.ReadAsync(refresh: false, CancellationToken.None);

        Assert.Equal(2, view.Machines.Count);
        Assert.Equal(["hub"], view.Machines[0].Nodes.Select(node => node.Name));
        Assert.Equal(["worker", "eyes"], view.Machines[1].Nodes.Select(node => node.Name));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Installed_models_come_with_size_and_details_and_the_ones_the_fleet_uses_are_marked()
    {
        FleetNodeDefinition[] nodes =
        [
            Node("worker", "worker-a.example.test", "mid:14b"),
            Node("eyes", "worker-a.example.test", "see", vision: true)
        ];
        MachineInventory inventory = Inventory(nodes, Answer(_ => Tags(("small:4b", 2_500_000_000), ("mid:14b", 9_000_000_000), ("see:latest", 6_000_000_000))));

        MachineView machine = Assert.Single((await inventory.ReadAsync(false, CancellationToken.None)).Machines);

        Assert.True(machine.Reachable);
        Assert.Equal(["mid:14b", "see:latest", "small:4b"], machine.Models!.Select(model => model.Name));
        InstalledModelView used = machine.Models![0];
        Assert.Equal(9_000_000_000, used.SizeBytes);
        Assert.Equal("30.5B", used.ParameterSize);
        Assert.Equal("Q4_K_M", used.Quantization);
        Assert.Equal("qwen3", used.Family);
        Assert.Equal(["worker"], used.UsedBy);
        // A model named without a tag is the one Ollama lists as name:latest.
        Assert.Equal(["eyes"], machine.Models![1].UsedBy);
        Assert.Empty(machine.Models![2].UsedBy);
        Assert.Empty(machine.Missing);
    }

    [Fact]
    public async Task A_configured_model_the_machine_does_not_have_is_flagged()
    {
        FleetNodeDefinition[] nodes = [Node("worker", "worker-a.example.test", "gone:35b")];
        MachineInventory inventory = Inventory(nodes, Answer(_ => Tags(("small:4b", 2_500_000_000))));

        MachineView machine = Assert.Single((await inventory.ReadAsync(false, CancellationToken.None)).Machines);

        MissingModelView missing = Assert.Single(machine.Missing);
        Assert.Equal("worker", missing.Node);
        Assert.Equal("gone:35b", missing.Model);
    }

    [Fact]
    public async Task A_machine_that_does_not_answer_is_shown_as_unreachable_without_holding_up_the_others()
    {
        FleetNodeDefinition[] nodes =
        [
            Node("worker", "worker-a.example.test", "mid:14b"),
            Node("slow", "worker-b.example.test", "tiny:1b")
        ];
        MachineInventory inventory = Inventory(nodes, async request =>
        {
            if (request.RequestUri!.Host == "worker-b.example.test")
            {
                await Task.Delay(Timeout.Infinite, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
            }

            return ReplyHandler.Response(Tags(("mid:14b", 9_000_000_000)));
        }, limits: new MachineInventoryLimits(TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(2)));

        var watch = System.Diagnostics.Stopwatch.StartNew();
        MachineInventoryView view = await inventory.ReadAsync(false, CancellationToken.None);
        watch.Stop();

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"took {watch.Elapsed}");
        Assert.True(view.Machines[0].Reachable);
        Assert.False(view.Machines[1].Reachable);
        Assert.Null(view.Machines[1].Models);
        Assert.Contains("did not answer", view.Machines[1].ModelsProblem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_server_used_only_by_turned_off_entries_is_not_contacted_at_all()
    {
        int calls = 0;
        var shells = new FakeShells();
        FleetNodeDefinition[] nodes =
        [
            Node("eyes", "worker-c.example.test", "see:7b", vision: true, visionMode: NodeVisionMode.Off, workspace: LinuxWorkspace)
        ];
        MachineInventory inventory = Inventory(nodes, _ =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult(ReplyHandler.Response(Tags()));
        }, shells);

        MachineView machine = Assert.Single((await inventory.ReadAsync(false, CancellationToken.None)).Machines);

        Assert.Equal(0, calls);
        Assert.Empty(shells.Opened);
        Assert.Null(machine.Reachable);
        Assert.True(machine.TurnedOff);
        Assert.Equal("unknown", machine.Hardware.State);
    }

    [Fact]
    public async Task A_turned_off_entry_on_a_server_another_entry_uses_does_not_stop_the_server_being_read()
    {
        FleetNodeDefinition[] nodes =
        [
            Node("worker", "worker-a.example.test", "mid:14b"),
            Node("eyes", "worker-a.example.test", "see:7b", vision: true, visionMode: NodeVisionMode.Off)
        ];
        MachineInventory inventory = Inventory(nodes, Answer(_ => Tags(("mid:14b", 9_000_000_000))));

        MachineView machine = Assert.Single((await inventory.ReadAsync(false, CancellationToken.None)).Machines);

        Assert.True(machine.Reachable);
        Assert.False(machine.TurnedOff);
        Assert.True(machine.Nodes[1].TurnedOff);
    }

    [Fact]
    public async Task Without_an_SSH_workspace_a_remote_machine_hardware_is_unknown_and_never_guessed()
    {
        var shells = new FakeShells();
        MachineInventory inventory = Inventory([Node("worker", "worker-a.example.test", "mid:14b")], Answer(_ => Tags()), shells);

        MachineView machine = Assert.Single((await inventory.ReadAsync(false, CancellationToken.None)).Machines);

        Assert.Equal("unknown", machine.Hardware.State);
        Assert.Empty(machine.Hardware.Gpus);
        Assert.Null(machine.Hardware.VramGb);
        Assert.Null(machine.Hardware.RamGb);
        Assert.Contains("SSH", machine.Hardware.Reason, StringComparison.Ordinal);
        Assert.Empty(shells.Opened);
    }

    [Fact]
    public async Task This_computer_is_read_locally()
    {
        MachineInventory inventory = Inventory([Node("hub", "127.0.0.1", "big:30b", fallback: true)], Answer(_ => Tags()));

        MachineView machine = Assert.Single((await inventory.ReadAsync(false, CancellationToken.None)).Machines);

        Assert.True(machine.ThisComputer);
        Assert.Equal("known", machine.Hardware.State);
        Assert.Equal("this-computer", machine.Hardware.Source);
        Assert.Equal(16, machine.Hardware.VramGb);
        Assert.Equal(64, machine.Hardware.RamGb);
    }

    [Fact]
    public async Task A_linux_workspace_is_read_over_SSH_with_fixed_commands()
    {
        var shells = new FakeShells();
        MachineInventory inventory = Inventory([Node("worker", "worker-b.example.test", "mid:14b", workspace: LinuxWorkspace)], Answer(_ => Tags()), shells);

        MachineView machine = Assert.Single((await inventory.ReadAsync(false, CancellationToken.None)).Machines);

        Assert.Equal("known", machine.Hardware.State);
        Assert.Equal("ssh", machine.Hardware.Source);
        Assert.Equal("linux", machine.Hardware.Os);
        Assert.Equal(new GpuCard("NVIDIA GeForce GTX 1660", 6.0), Assert.Single(machine.Hardware.Gpus));
        Assert.Equal(15.5, machine.Hardware.RamGb);
        Assert.Same(LinuxWorkspace, Assert.Single(shells.Opened));
        Assert.All(shells.Commands, command => Assert.Contains(command, RemoteHardware.LinuxCommands));
    }

    [Fact]
    public async Task A_windows_workspace_without_nvidia_smi_falls_back_to_the_display_adapters()
    {
        var shells = new FakeShells { Linux = false, Nvidia = false };
        MachineInventory inventory = Inventory([Node("worker", "worker-a.example.test", "mid:14b", workspace: WindowsWorkspace)], Answer(_ => Tags()), shells);

        MachineView machine = Assert.Single((await inventory.ReadAsync(false, CancellationToken.None)).Machines);

        Assert.Equal("known", machine.Hardware.State);
        Assert.Equal("windows", machine.Hardware.Os);
        Assert.Equal(new GpuCard("Some Adapter", 8.0), Assert.Single(machine.Hardware.Gpus));
        Assert.Equal(31.9, machine.Hardware.RamGb);
        Assert.All(shells.Commands, command => Assert.Contains(command, RemoteHardware.WindowsCommands));
    }

    [Fact]
    public async Task Hardware_is_read_once_and_reused_until_a_refresh_asks_again()
    {
        var shells = new FakeShells();
        MachineInventory inventory = Inventory([Node("worker", "worker-b.example.test", "mid:14b", workspace: LinuxWorkspace)], Answer(_ => Tags()), shells);

        await inventory.ReadAsync(false, CancellationToken.None);
        await inventory.ReadAsync(false, CancellationToken.None);
        Assert.Single(shells.Opened);

        await inventory.ReadAsync(true, CancellationToken.None);
        Assert.Equal(2, shells.Opened.Count);
    }

    [Fact]
    public async Task A_refresh_right_after_a_reading_reuses_it()
    {
        var clock = new ManualClock();
        var shells = new FakeShells();
        MachineInventory inventory = Inventory([Node("worker", "worker-b.example.test", "mid:14b", workspace: LinuxWorkspace)], Answer(_ => Tags()), shells, time: clock,
            limits: new MachineInventoryLimits(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(2), TimeSpan.FromSeconds(10)));

        await inventory.ReadAsync(false, CancellationToken.None);
        await inventory.ReadAsync(true, CancellationToken.None);
        Assert.Single(shells.Opened);

        clock.Advance(TimeSpan.FromSeconds(11));
        await inventory.ReadAsync(true, CancellationToken.None);
        Assert.Equal(2, shells.Opened.Count);
    }

    [Fact]
    public async Task A_failed_read_is_tried_again_after_a_short_while_and_a_good_one_after_a_long_while()
    {
        var clock = new ManualClock();
        var shells = new FakeShells { Fail = true };
        MachineInventory inventory = Inventory([Node("worker", "worker-b.example.test", "mid:14b", workspace: LinuxWorkspace)], Answer(_ => Tags()), shells, time: clock);

        MachineView failed = Assert.Single((await inventory.ReadAsync(false, CancellationToken.None)).Machines);
        Assert.Equal("failed", failed.Hardware.State);

        clock.Advance(TimeSpan.FromMinutes(1));
        await inventory.ReadAsync(false, CancellationToken.None);
        Assert.Single(shells.Opened);

        shells.Fail = false;
        clock.Advance(TimeSpan.FromMinutes(2));
        MachineView known = Assert.Single((await inventory.ReadAsync(false, CancellationToken.None)).Machines);
        Assert.Equal("known", known.Hardware.State);
        Assert.Equal(2, shells.Opened.Count);

        clock.Advance(TimeSpan.FromMinutes(29));
        await inventory.ReadAsync(false, CancellationToken.None);
        Assert.Equal(2, shells.Opened.Count);

        clock.Advance(TimeSpan.FromMinutes(2));
        await inventory.ReadAsync(false, CancellationToken.None);
        Assert.Equal(3, shells.Opened.Count);
    }

    [Fact]
    public async Task A_slow_hardware_read_shows_as_checking_and_does_not_hold_up_the_answer()
    {
        var release = new TaskCompletionSource();
        var shells = new FakeShells { Gate = release.Task };
        MachineInventory inventory = Inventory([Node("worker", "worker-b.example.test", "mid:14b", workspace: LinuxWorkspace)], Answer(_ => Tags()), shells,
            limits: new MachineInventoryLimits(TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(2)));

        MachineView checking = Assert.Single((await inventory.ReadAsync(false, CancellationToken.None)).Machines);
        Assert.Equal("checking", checking.Hardware.State);
        // Asked again while the reading still runs: it is neither waited for nor started twice.
        MachineView stillChecking = Assert.Single((await inventory.ReadAsync(true, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5))).Machines);
        Assert.Equal("checking", stillChecking.Hardware.State);

        release.SetResult();
        await Task.Delay(200);
        MachineView known = Assert.Single((await inventory.ReadAsync(false, CancellationToken.None)).Machines);
        Assert.Equal("known", known.Hardware.State);
        Assert.Single(shells.Opened);
    }

    [Fact]
    public async Task A_workspace_without_a_pinned_host_key_is_not_contacted()
    {
        var shells = new FakeShells();
        FleetWorkerWorkspaceConfig unpinned = LinuxWorkspace with { HostKey = string.Empty };
        MachineInventory inventory = Inventory([Node("worker", "worker-b.example.test", "mid:14b", workspace: unpinned)], Answer(_ => Tags()), shells);

        MachineView machine = Assert.Single((await inventory.ReadAsync(false, CancellationToken.None)).Machines);

        Assert.Equal("unknown", machine.Hardware.State);
        Assert.Contains("host key", machine.Hardware.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(shells.Opened);
    }

    [Fact]
    public async Task A_server_reached_through_the_OpenAI_style_API_is_not_asked_for_an_Ollama_model_list()
    {
        int calls = 0;
        MachineInventory inventory = Inventory([Node("studio", "worker-a.example.test", "local-model", api: "openai")], _ =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult(ReplyHandler.Response(Tags()));
        });

        MachineView machine = Assert.Single((await inventory.ReadAsync(false, CancellationToken.None)).Machines);

        Assert.Equal(0, calls);
        Assert.Null(machine.Models);
        Assert.Equal("openai", machine.Api);
        Assert.NotNull(machine.ModelsProblem);
    }

    [Fact]
    public async Task A_magnitude_server_lists_its_models_by_name_and_an_entry_using_its_id_is_marked()
    {
        var paths = new List<string>();
        FleetNodeDefinition node = new("fast", new Uri("http://worker-a.example.test:10100/inference/v1"), "local:cyber:1b", "test",
            FleetTiers.Standard, false, false, Api: "magnitude");
        MachineInventory inventory = Inventory([node], request =>
        {
            lock (paths)
            {
                paths.Add(request.RequestUri!.AbsolutePath);
            }

            return Task.FromResult(ReplyHandler.Response(
                "{\"data\":[{\"id\":\"local:cyber:1b\",\"name\":\"qwen4-cyber:35b\"},{\"id\":\"local:other:2c\",\"name\":\"qwen4:35b\"}]}"));
        });

        MachineView machine = Assert.Single((await inventory.ReadAsync(false, CancellationToken.None)).Machines);

        Assert.Equal("magnitude", machine.Api);
        Assert.True(machine.Reachable);
        Assert.Equal(["/inference/v1/models"], paths.Where(path => !path.Contains("/api/", StringComparison.Ordinal)));
        Assert.DoesNotContain("/api/tags", paths);
        InstalledModelView used = Assert.Single(machine.Models!, model => model.Name == "qwen4-cyber:35b");
        Assert.Equal(["fast"], used.UsedBy);
        Assert.Empty(machine.Missing);
    }

    [Fact]
    public async Task A_junie_server_lists_its_model_by_its_id_and_an_entry_spelled_in_other_case_is_marked_as_used()
    {
        var paths = new List<string>();
        FleetNodeDefinition node = new("fast", new Uri("http://worker-a.example.test:19239/v1"), "qwen4-35b-a3b-ud-q3_k_xl", "test",
            FleetTiers.Standard, false, false, Api: "junie");
        MachineInventory inventory = Inventory([node], request =>
        {
            lock (paths)
            {
                paths.Add(request.RequestUri!.AbsolutePath);
            }

            return Task.FromResult(ReplyHandler.Response("{\"object\":\"list\",\"data\":[{\"id\":\"Qwen4-35B-A3B-UD-Q3_K_XL\",\"object\":\"model\"}]}"));
        });

        MachineView machine = Assert.Single((await inventory.ReadAsync(false, CancellationToken.None)).Machines);

        Assert.Equal("junie", machine.Api);
        Assert.True(machine.Reachable);
        Assert.Equal(["/v1/models"], paths.Where(path => !path.Contains("/api/", StringComparison.Ordinal)));
        Assert.DoesNotContain("/api/tags", paths);
        InstalledModelView used = Assert.Single(machine.Models!);
        Assert.Equal("Qwen4-35B-A3B-UD-Q3_K_XL", used.Name);
        Assert.Equal(["fast"], used.UsedBy);
        Assert.Empty(machine.Missing);
    }

    [Theory]
    [InlineData("junie", "FLEET_JUNIE_API_KEY")]
    [InlineData("magnitude", "FLEET_MAGNITUDE_API_KEY")]
    public async Task A_server_that_refuses_the_key_is_reported_with_the_setting_that_holds_it(string api, string setting)
    {
        string path = api == "junie" ? "/v1" : "/inference/v1";
        FleetNodeDefinition node = new("fast", new Uri($"http://worker-a.example.test:19239{path}"), "m", "test", FleetTiers.Standard, false, false, Api: api);
        MachineInventory inventory = Inventory([node], _ => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Unauthorized)));

        MachineView machine = Assert.Single((await inventory.ReadAsync(false, CancellationToken.None)).Machines);

        Assert.False(machine.Reachable);
        Assert.Contains(setting, machine.ModelsProblem, StringComparison.Ordinal);
        Assert.DoesNotContain("worker-a.example.test", machine.ModelsProblem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_answer_carries_no_address_user_key_or_host_key()
    {
        var shells = new FakeShells { Fail = true };
        FleetNodeDefinition[] nodes =
        [
            Node("worker", "worker-a.example.test", "mid:14b", workspace: WindowsWorkspace),
            Node("other", "worker-b.example.test", "mid:14b", workspace: LinuxWorkspace)
        ];
        MachineInventory inventory = Inventory(nodes, Answer(_ => null), shells);

        MachineInventoryView view = await inventory.ReadAsync(false, CancellationToken.None);
        string json = JsonSerializer.Serialize(view, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.DoesNotContain("example.test", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("fleetworker", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("keys", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(HostKey, json, StringComparison.Ordinal);
        Assert.DoesNotContain("11434", json, StringComparison.Ordinal);
    }

    /// <summary>A handler that answers each request from an async function, so a test can hold an answer back.</summary>
    private sealed class AsyncReplyHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> reply) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            await reply(request).WaitAsync(cancellationToken);
    }

    /// <summary>SSH sign-ins that answer the hardware commands as a Linux or a Windows machine would.</summary>
    private sealed class FakeShells : IWorkspaceShellFactory
    {
        public bool Linux { get; init; } = true;

        public bool Nvidia { get; init; } = true;

        public bool Fail { get; set; }

        public Task? Gate { get; init; }

        public List<FleetWorkerWorkspaceConfig> Opened { get; } = [];

        public List<string> Commands { get; } = [];

        public async Task<IRemoteShell> OpenAsync(FleetWorkerWorkspaceConfig workspace, CancellationToken cancellationToken)
        {
            lock (Opened)
            {
                Opened.Add(workspace);
            }

            if (Gate is not null)
            {
                await Gate.WaitAsync(cancellationToken);
            }

            if (Fail)
            {
                throw new WorkspaceShellException("Could not connect over SSH.");
            }

            return new Shell(this);
        }

        private sealed class Shell(FakeShells owner) : IRemoteShell
        {
            public Task<RemoteResult> RunAsync(string command, TimeSpan timeout, CancellationToken cancellationToken)
            {
                lock (owner.Commands)
                {
                    owner.Commands.Add(command);
                }

                RemoteResult result = command switch
                {
                    _ when command.StartsWith("nvidia-smi", StringComparison.Ordinal) => owner.Nvidia
                        ? new RemoteResult(0, owner.Linux ? "NVIDIA GeForce GTX 1660, 6144" : "NVIDIA GeForce RTX 3070, 8192", string.Empty)
                        : new RemoteResult(1, string.Empty, "not recognized"),
                    _ when command.Contains("MemTotal", StringComparison.Ordinal) => new RemoteResult(0, "MemTotal:       16252928 kB", string.Empty),
                    _ when command.Contains("TotalPhysicalMemory", StringComparison.Ordinal) => new RemoteResult(0, "34253836288", string.Empty),
                    _ when command.Contains("qwMemorySize", StringComparison.Ordinal) =>
                        new RemoteResult(0, "\"DriverDesc\",\"HardwareInformation.qwMemorySize\"\r\n\"Some Adapter\",\"8589934592\"", string.Empty),
                    _ => new RemoteResult(127, string.Empty, "unknown command")
                };
                return Task.FromResult(result);
            }

            public void Dispose()
            {
            }
        }
    }
}
