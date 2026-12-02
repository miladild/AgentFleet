using System.Diagnostics;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace AgentFleet;

/// <summary>
/// Span telemetry for the model and agent calls. It is off unless the setting turns it on, and the tag allow-list keeps
/// prompt and tool text out of every exported span.
/// </summary>
internal static class FleetTelemetry
{
    /// <summary>The activity source name of the fleet's own spans.</summary>
    internal const string SourceName = "AgentFleet";

    /// <summary>The activity source the fleet's own plan spans start from.</summary>
    internal static readonly ActivitySource Source = new(SourceName);
    private const string ModelSourceName = "AgentFleet.Model";
    private const string AgentSourceName = "AgentFleet.Agent";

    private static int _liveProviders;

    /// <summary>True only while a provider returned by Configure has not been disposed.</summary>
    public static bool Enabled => Volatile.Read(ref _liveProviders) > 0;

    /// <summary>
    /// Returns null (telemetry off) for an empty or "off" setting, and for any value it does not recognise: a typo must
    /// not stop the backend at startup, so it logs one warning and carries on without telemetry.
    /// </summary>
    public static IDisposable? Configure(string? setting, string logsFolder, ILogger? logger = null)
    {
        string mode = string.IsNullOrWhiteSpace(setting) ? "off" : setting.Trim().ToLowerInvariant();
        if (mode == "off") return null;
        if (mode is not ("file" or "otlp"))
        {
            logger?.LogWarning("FLEET_TELEMETRY \"{Value}\" is not recognised; use off, file or otlp. Telemetry stays off.", setting);
            return null;
        }

        // Registered before the exporter, so every exporter sees only the allow-listed tags.
        TracerProviderBuilder builder = Sdk.CreateTracerProviderBuilder()
            .AddSource(SourceName, ModelSourceName, AgentSourceName, "Microsoft.Extensions.AI", "Microsoft.Agents.AI")
            .AddProcessor(new AllowListActivityProcessor());
        if (mode == "file")
        {
            Directory.CreateDirectory(logsFolder);
            builder.AddProcessor(new SimpleActivityExportProcessor(new JsonLinesActivityExporter(logsFolder)));
        }
        else
        {
            builder.AddOtlpExporter();
        }
        TracerProvider traces = builder.Build();

        // Only the otlp mode has a reader for metrics; a meter provider in file mode would collect and drop everything.
        MeterProvider? meters = null;
        if (mode == "otlp")
        {
            meters = Sdk.CreateMeterProviderBuilder()
                .AddMeter("Microsoft.Extensions.AI", "Microsoft.Agents.AI")
                .AddOtlpExporter()
                .Build();
        }

        Interlocked.Increment(ref _liveProviders);
        return new TelemetryProviders(traces, meters);
    }

    /// <summary>
    /// Wraps a model client in span telemetry only while telemetry is on; with it off the same instance comes back, so
    /// the object graph is exactly what it was without the feature. Sensitive data stays off: no prompt or tool text.
    /// </summary>
    public static IChatClient Instrument(IChatClient client, ILoggerFactory loggerFactory) =>
        Enabled
            ? new ChatClientBuilder(client)
                .UseOpenTelemetry(loggerFactory, ModelSourceName, telemetry => telemetry.EnableSensitiveData = false)
                .Build()
            : client;

    /// <summary>The agent-level counterpart of the model wrapper: one span per agent run, same rules.</summary>
    public static AIAgent Instrument(AIAgent agent, IServiceProvider services) =>
        Enabled
            ? agent.AsBuilder()
                .UseOpenTelemetry(AgentSourceName, telemetry => telemetry.EnableSensitiveData = false)
                .Build(services)
            : agent;

    /// <summary>
    /// The tags a span may carry out of the process. This is an allow-list, not a block-list: the framework adds tags for
    /// tool schemas, messages and instructions, and a release that adds a content-bearing tag must not leak through it.
    /// Tool schemas alone are kilobytes per model call, so they are dropped for size as well as for privacy.
    /// </summary>
    internal static readonly string[] AllowedTagNames =
    [
        "gen_ai.operation.name",
        "gen_ai.provider.name",
        "gen_ai.request.model",
        "gen_ai.response.model",
        "gen_ai.response.id",
        "gen_ai.response.finish_reasons",
        "gen_ai.tool.name",
        "gen_ai.tool.call.id",
        "gen_ai.agent.id",
        "gen_ai.agent.name",
        "gen_ai.conversation.id",
        "error.type",
    ];

    private static readonly string[] AllowedTagPrefixes = ["fleet.", "gen_ai.usage."];

    /// <summary>Longest string tag value written; a longer value is cut and marked, as a second guard for any tag we allow.</summary>
    internal const int MaxTagTextLength = 256;
    /// <summary>Appended to a string tag value that was cut to the length limit, so the cut is visible.</summary>
    internal const string TruncationMarker = "...";

    /// <summary>True when a tag name is on the allow-list or starts with an allowed prefix.</summary>
    internal static bool IsAllowedTag(string key) =>
        AllowedTagNames.Contains(key, StringComparer.Ordinal) ||
        AllowedTagPrefixes.Any(prefix => key.StartsWith(prefix, StringComparison.Ordinal));

    /// <summary>Cuts a string tag value to the length limit; any other value is returned unchanged.</summary>
    internal static object? LimitTagValue(object? value) =>
        value is string text && text.Length > MaxTagTextLength ? text[..MaxTagTextLength] + TruncationMarker : value;

    /// <summary>Removes every tag that is not allowed and caps the rest, before any exporter sees the span.</summary>
    internal sealed class AllowListActivityProcessor : BaseProcessor<Activity>
    {
        /// <summary>Runs as each span ends, before any exporter sees it.</summary>
        /// <param name="data">The span that ended; its disallowed tags are cleared in place.</param>
        public override void OnEnd(Activity data)
        {
            foreach (KeyValuePair<string, object?> tag in data.TagObjects.ToArray())
            {
                if (!IsAllowedTag(tag.Key))
                {
                    data.SetTag(tag.Key, null);
                    continue;
                }
                object? limited = LimitTagValue(tag.Value);
                if (!ReferenceEquals(limited, tag.Value)) data.SetTag(tag.Key, limited);
            }
        }
    }

    private sealed class TelemetryProviders(TracerProvider traces, MeterProvider? meters) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            Interlocked.Decrement(ref _liveProviders);
            meters?.Dispose();
            traces.Dispose();
        }
    }

    /// <summary>Starts the span of one plan round, tagged with the plan's identifiers.</summary>
    /// <param name="tags">The plan, step, attempt and node values to tag the span with.</param>
    public static Activity? StartPlanRound(PlanActivityTags tags) => StartPlan("plan.round", tags);

    /// <summary>Starts the span of one plan check, tagged the same way as a round.</summary>
    /// <param name="tags">The plan, step, attempt and node values to tag the span with.</param>
    public static Activity? StartPlanCheck(PlanActivityTags tags) => StartPlan("plan.check", tags);

    private static Activity? StartPlan(string name, PlanActivityTags tags)
    {
        Activity? activity = Source.StartActivity(name, ActivityKind.Internal);
        activity?.SetTag("fleet.plan_id", tags.PlanId);
        activity?.SetTag("fleet.step_id", tags.StepId);
        activity?.SetTag("fleet.attempt", tags.Attempt);
        activity?.SetTag("fleet.round", tags.Round);
        activity?.SetTag("fleet.rung", tags.Rung);
        activity?.SetTag("fleet.workspace_node", tags.WorkspaceNode);
        activity?.SetTag("fleet.model_node", tags.ModelNode);
        return activity;
    }

    private sealed class JsonLinesActivityExporter(string folder) : BaseExporter<Activity>
    {
        private readonly object _gate = new();

        public override ExportResult Export(in Batch<Activity> batch)
        {
            try
            {
                lock (_gate)
                {
                    foreach (Activity activity in batch)
                    {
                        AppendSpan(activity);
                    }

                    DeleteExpiredFiles();
                }
                return ExportResult.Success;
            }
            catch
            {
                return ExportResult.Failure;
            }
        }

        // One span per line, in the file of the day it started.
        private void AppendSpan(Activity activity)
        {
            DateTime spanDate = activity.StartTimeUtc.ToLocalTime().Date;
            string path = Path.Combine(folder, $"telemetry-{spanDate:yyyyMMdd}.jsonl");
            File.AppendAllText(path, JsonSerializer.Serialize(SpanRecord(activity)) + Environment.NewLine);
        }

        private static Dictionary<string, object?> SpanRecord(Activity activity) => new()
        {
            ["name"] = activity.DisplayName,
            ["trace_id"] = activity.TraceId.ToHexString(),
            ["span_id"] = activity.SpanId.ToHexString(),
            ["parent_span_id"] = activity.ParentSpanId == default ? null : activity.ParentSpanId.ToHexString(),
            ["kind"] = activity.Kind.ToString(),
            ["start_time_utc"] = activity.StartTimeUtc,
            ["duration_ms"] = activity.Duration.TotalMilliseconds,
            ["status"] = activity.Status.ToString(),
            ["tags"] = activity.TagObjects.Where(tag => tag.Value is not null)
                .ToDictionary(tag => tag.Key, tag => LimitTagValue(tag.Value))
        };

        // Keeps two weeks of span files; older day files are removed on each export.
        private void DeleteExpiredFiles()
        {
            DateTime today = DateTime.Now.Date;
            foreach (string oldFile in Directory.EnumerateFiles(folder, "telemetry-????????.jsonl"))
            {
                if (DateTime.TryParseExact(Path.GetFileNameWithoutExtension(oldFile).AsSpan("telemetry-".Length),
                    "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out DateTime date) && date.Date < today.AddDays(-13))
                    File.Delete(oldFile);
            }
        }
    }
}
