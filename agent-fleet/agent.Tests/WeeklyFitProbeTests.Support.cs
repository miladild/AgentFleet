using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace AgentFleet.Tests;

public sealed partial class WeeklyFitProbeTests : IDisposable
{
    private static readonly FleetNodeConfig HubNode = new("hub", "http://127.0.0.1:11434/v1", "model-x", "hub", "heavy", Fallback: true);
    private static readonly FleetNodeConfig WorkerA = new("worker-a", "http://192.0.2.10:11434/v1", "model-x", "worker", "standard");
    private static readonly FleetNodeConfig WorkerB = new("worker-b", "http://192.0.2.11:11434/v1", "model-x", "worker", "light");
    private static readonly FleetNodeConfig VisionNode = new("vision", "http://192.0.2.12:11434/v1", "model-x", "vision", Vision: true);
    private static readonly FleetNodeConfig OpenAiNode = new("compatible", "http://192.0.2.13:11434/v1", "model-x", "worker", Api: "openai");
    private static readonly FleetWeeklyProbeConfig SundayMornings = new(true, "sunday", 2, 4);

    private readonly ScratchFolder _directory = new("fleet-weekly-tests-");
    private readonly List<MeasurementWatch> _watches = [];
    private readonly IConfiguration _configuration;
    private readonly FleetConfigStore _configStore;
    private readonly FleetOptions _options;
    private readonly FleetPlanStore _plans;
    private readonly MeasuringMachines _measuringMachines = new();
    private readonly FakeWeeklyApi _api = new();

    public WeeklyFitProbeTests()
    {
        _configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["FLEET_CONFIG_PATH"] = Path.Combine(_directory, "fleet.config.json"),
            ["FLEET_PLANS_DIR"] = Path.Combine(_directory, "plans"),
            ["FLEET_LAB_DIR"] = Path.Combine(_directory, "lab")
        }).Build();
        _configStore = new FleetConfigStore(_configuration);
        _configStore.Save(_configStore.Current with { Nodes = [HubNode, WorkerA, WorkerB, VisionNode, OpenAiNode] });
        _options = FleetOptions.Load(_configuration, _configStore);
        _plans = new FleetPlanStore(_configuration);
    }

    // A measurement runs and ends on a background thread, and a test may finish while one still writes into the lab folder: the
    // history lines, the marker file, and the weekly service's state file. A delete that races with those writes fails, or the
    // writes put files back into the folder just emptied. So every measurement the test started is stopped and waited for first.
    public void Dispose()
    {
        try
        {
            foreach (MeasurementWatch watch in _watches) watch.WaitForTheEnd();
        }
        finally
        {
            _directory.Dispose();
        }
    }

    private string StatePath => Path.Combine(_directory, "lab", "weekly-fit-state.json");

    private WindowClock RealWeekClock()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Configure(true, now.DayOfWeek.ToString(), now.Hour, 12);
        return Clock(now);
    }

    private static WindowClock Clock(DateTimeOffset utc, TimeZoneInfo? zone = null) => new(zone ?? TimeZoneInfo.Utc) { UtcNow = utc };

    private static DateTimeOffset SundayAt(int hour, int minute = 0) => new(2026, 10, 18, hour, minute, 0, TimeSpan.Zero);

    private void SeedHistory(string node, string model, DateTimeOffset when, double tokensPerSecond = 64, int context = 12288)
    {
        var entry = new FitProbeHistoryEntry("seeded-" + node, when, "192.0.2.1:11434", node, model, "sha256:first", "1.2.3",
            context, "ok", 1.0, tokensPerSecond, 2.0, null);
        Directory.CreateDirectory(Path.Combine(_directory, "lab"));
        File.AppendAllText(
            Path.Combine(_directory, "lab", "fit-history.jsonl"),
            JsonSerializer.Serialize(entry, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }) + Environment.NewLine);
    }

    // One wake-up of the weekly service. Returns the measurement it started, once that measurement has been recorded.
    private static async Task<FitProbeJobSnapshot> RunWeeklyAsync(WeeklyFitProbeService weekly, FitProbeService fit)
    {
        HashSet<string> known = fit.List().Select(job => job.Id).ToHashSet(StringComparer.Ordinal);
        DateTimeOffset? lastRun = weekly.Status().LastRunUtc;
        await weekly.TickAsync(CancellationToken.None);
        string id = fit.List().Single(job => !known.Contains(job.Id)).Id;
        await WaitUntilAsync(() => weekly.Status().LastRunUtc != lastRun, "The weekly run was not recorded.");
        return fit.List().Single(job => job.Id == id);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string because)
    {
        for (int attempt = 0; attempt < 500; attempt++)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(10);
        }

        throw new TimeoutException(because);
    }

    // Counts the measurements of one service that have run to their very end. A measurement ends by marking the job finished,
    // removing its marker file and then calling the listeners in the order they were added, the weekly service's among them (it
    // reads the history and saves its state). This listener is added after the weekly service's, so it is called last: once it has
    // heard a measurement end, nothing more is written for it.
    private sealed class MeasurementWatch(FitProbeService fit)
    {
        private static readonly TimeSpan TimeToEnd = TimeSpan.FromSeconds(10);
        private int _ended;

        public FitProbeService Fit => fit;

        // Puts the listener behind every other one: a listener that is already added is moved to the end of the line.
        public void Listen()
        {
            fit.Finished -= OnFinished;
            fit.Finished += OnFinished;
        }

        // Stops what still measures, then waits until every measurement the service started has ended.
        public void WaitForTheEnd()
        {
            fit.CancelAll("The test is over.");
            bool ended = SpinWait.SpinUntil(() => Volatile.Read(ref _ended) >= fit.List().Count, TimeToEnd);
            Assert.True(ended, $"A measurement had not ended {TimeToEnd.TotalSeconds:0} seconds after the test finished.");
        }

        private void OnFinished(FitProbeJobSnapshot job) => Interlocked.Increment(ref _ended);
    }

    private sealed class WindowClock(TimeZoneInfo zone) : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; }

        public override DateTimeOffset GetUtcNow() => UtcNow;

        public override TimeZoneInfo LocalTimeZone => zone;
    }

    private sealed class RecordingSender : IWeeklyFitNoticeSender
    {
        private readonly List<WeeklyFitNotice> _notices = [];

        public IReadOnlyList<WeeklyFitNotice> Notices
        {
            get
            {
                lock (_notices) return _notices.ToArray();
            }
        }

        public Task SendAsync(WeeklyFitNotice notice)
        {
            lock (_notices) _notices.Add(notice);
            return Task.CompletedTask;
        }
    }

    // Stands in for an Ollama machine. Each size's speed and graphics-memory share come from Behaviour, so a test can
    // make a machine slower or spill a size onto the processor from one week to the next.
    private sealed class FakeWeeklyApi : HttpMessageHandler
    {
        private readonly object _gate = new();
        private readonly List<(string Host, string Path)> _requests = [];
        private bool _loaded;
        private int _context;

        public Func<int, (double EvalSeconds, int GpuPercent)> Behaviour { get; set; } = _ => (1.0, 100);

        public int MaximumContext { get; set; } = 32768;

        public bool ExternallyLoaded { get; set; }

        public bool HoldChat { get; set; }

        // Holds the reply to a size from this context up, so a measurement can be stopped part way through.
        public int? HoldChatFromContext { get; set; }

        public HashSet<string> Unresponsive { get; } = new(StringComparer.Ordinal);

        public Action? OnPs { get; set; }

        public bool BreakTags { get; set; }

        public TaskCompletionSource ChatStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IReadOnlyList<(string Host, string Path)> Requests
        {
            get
            {
                lock (_gate) return _requests.ToArray();
            }
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            string path = request.RequestUri!.AbsolutePath;
            lock (_gate) _requests.Add((request.RequestUri.Host, path));
            if (path == "/api/tags" && BreakTags)
            {
                throw new NotSupportedException("The server answered in a form this probe does not expect.");
            }

            if (path == "/api/ps")
            {
                OnPs?.Invoke();
                if (Unresponsive.Contains(request.RequestUri.Host))
                {
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                }
            }

            if (path == "/api/chat" && (HoldChat || (HoldChatFromContext is { } from && ContextOf(body) >= from)))
            {
                ChatStarted.TrySetResult();
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            string json = path switch
            {
                "/api/tags" => "{\"models\":[{\"name\":\"model-x:latest\",\"digest\":\"sha256:first\"}]}",
                "/api/version" => "{\"version\":\"1.2.3\"}",
                "/api/show" => "{\"model_info\":{\"test.context_length\":" + MaximumContext.ToString(CultureInfo.InvariantCulture) + "}}",
                "/api/ps" => PsJson(),
                "/api/chat" => Chat(body),
                "/api/generate" => Generate(body),
                _ => "{}"
            };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }

        private string PsJson()
        {
            if (ExternallyLoaded)
            {
                return "{\"models\":[{\"name\":\"other-model:latest\",\"size\":10,\"size_vram\":10}]}";
            }

            lock (_gate)
            {
                if (!_loaded)
                {
                    return "{\"models\":[]}";
                }

                int share = Behaviour(_context).GpuPercent;
                return "{\"models\":[{\"name\":\"model-x:latest\",\"size\":100,\"size_vram\":" +
                       share.ToString(CultureInfo.InvariantCulture) + "}]}";
            }
        }

        private static int ContextOf(string body)
        {
            using JsonDocument request = JsonDocument.Parse(body);
            return request.RootElement.GetProperty("options").GetProperty("num_ctx").GetInt32();
        }

        private string Chat(string body)
        {
            using JsonDocument request = JsonDocument.Parse(body);
            int context = request.RootElement.GetProperty("options").GetProperty("num_ctx").GetInt32();
            (double seconds, _) = Behaviour(context);
            lock (_gate)
            {
                _loaded = true;
                _context = context;
            }

            long nanoseconds = (long)Math.Round(seconds * 1_000_000_000d);
            return "{\"done\":true,\"eval_count\":64,\"eval_duration\":" + nanoseconds.ToString(CultureInfo.InvariantCulture) +
                   ",\"load_duration\":2000000000}";
        }

        private string Generate(string body)
        {
            if (body.Contains("\"keep_alive\":0", StringComparison.Ordinal))
            {
                lock (_gate) _loaded = false;
            }

            return "{}";
        }
    }
}
