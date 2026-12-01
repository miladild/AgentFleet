using System.Diagnostics;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

public sealed partial class FleetFunctionInvokerTests
{
    [Fact]
    public async Task Tool_span_records_only_name_outcome_and_result_size()
    {
        var stopped = new List<Activity>();
        using ActivityListener listener = new()
        {
            ShouldListenTo = source => source.Name == FleetTelemetry.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity => stopped.Add(activity)
        };
        ActivitySource.AddActivityListener(listener);
        const string argumentMarker = "private-tool-argument";
        const string resultMarker = "private-tool-result";
        var tool = AIFunctionFactory.Create((string path) => resultMarker, "list_directory", "Lists.");
        var model = new ScriptedModel(round => round == 0
            ? new FunctionCallContent("tool-call", "list_directory", new Dictionary<string, object?> { ["path"] = argumentMarker })
            : null);

        await RunAsync(NewInvoker(), model, tool, runner: false);

        Activity span = Assert.Single(stopped, item => item.GetTagItem("fleet.tool") is not null);
        Assert.Equal("list_directory", span.GetTagItem("fleet.tool"));
        Assert.Equal("ok", span.GetTagItem("fleet.tool_outcome"));
        Assert.Equal(resultMarker.Length, span.GetTagItem("fleet.result_chars"));
        Assert.DoesNotContain(argumentMarker, string.Join(" ", span.TagObjects.Select(tag => tag.Value)));
        Assert.DoesNotContain(resultMarker, string.Join(" ", span.TagObjects.Select(tag => tag.Value)));
    }

    private const string PromptMarker = "private-prompt-marker";
    private const string ArgumentMarker = "private-tool-argument-marker";
    private const string ResultMarker = "private-tool-result-marker";

    // The chain the backend builds: model telemetry under function invocation and our invoker, then agent telemetry on top.
    private async Task RunProductionLikeTurnAsync()
    {
        var invoker = NewInvoker();
        var tool = AIFunctionFactory.Create((string path) => ResultMarker, "list_directory", "Lists.");
        var model = new ScriptedModel(round => round == 0
            ? new FunctionCallContent("c0", "list_directory", new Dictionary<string, object?> { ["path"] = ArgumentMarker })
            : null);
        IChatClient modelClient = new ChatClientBuilder(model)
            .UseOpenTelemetry(NullLoggerFactory.Instance, "AgentFleet.Model", client => client.EnableSensitiveData = false)
            .Build();
        IChatClient client = new ChatClientBuilder(modelClient).UseFunctionInvocation(null, o =>
        {
            o.IncludeDetailedErrors = true;
            o.MaximumIterationsPerRequest = 200;
            o.MaximumConsecutiveErrorsPerRequest = 6;
            o.FunctionInvoker = invoker.InvokeAsync;
        }).Build();
        var agent = new ChatClientAgent(client, instructions: "Answer briefly.", name: "fleet", tools: [tool]);
        AIAgent instrumented = agent.AsBuilder()
            .UseOpenTelemetry("AgentFleet.Agent", a => a.EnableSensitiveData = false)
            .Build(new ServiceCollection().BuildServiceProvider());

        using IDisposable scope = Scope(NewContextId());
        await instrumented.RunAsync(PromptMarker).WaitAsync(SafetyLimit);
    }

    // Every string an activity carries: its name, tag keys and values, event names and their tags, baggage.
    private static IEnumerable<string> TextOf(Activity activity)
    {
        yield return activity.DisplayName;
        foreach (KeyValuePair<string, object?> tag in activity.TagObjects)
        {
            yield return tag.Key;
            foreach (string value in StringsOf(tag.Value)) yield return value;
        }
        foreach (ActivityEvent evt in activity.Events)
        {
            yield return evt.Name;
            foreach (KeyValuePair<string, object?> tag in evt.Tags)
            {
                yield return tag.Key;
                foreach (string value in StringsOf(tag.Value)) yield return value;
            }
        }
        foreach (KeyValuePair<string, string?> item in activity.Baggage)
        {
            yield return item.Key;
            if (item.Value is not null) yield return item.Value;
        }
    }

    private static IEnumerable<string> StringsOf(object? value) => value switch
    {
        null => [],
        string text => [text],
        System.Collections.IEnumerable items => items.Cast<object?>().SelectMany(StringsOf),
        _ => [value.ToString() ?? string.Empty]
    };

    [Fact]
    public async Task Telemetry_on_the_tool_call_path_never_records_prompt_argument_or_result_text()
    {
        string folder = ScratchPaths.Unique("fleet-invoker-telemetry-");
        var captured = new List<Activity>();
        try
        {
            using IDisposable? provider = FleetTelemetry.Configure("file", folder);
            using ActivityListener listener = new()
            {
                ShouldListenTo = _ => true,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
                ActivityStopped = activity => { lock (captured) captured.Add(activity); }
            };
            ActivitySource.AddActivityListener(listener);

            await RunProductionLikeTurnAsync();

            Activity[] stopped;
            lock (captured) stopped = captured.ToArray();
            // The probe only means something if the framework's own spans are among those it inspected.
            Assert.Contains(stopped, activity => activity.GetTagItem("fleet.tool") is not null);
            Assert.Contains(stopped, activity => activity.DisplayName.StartsWith("execute_tool", StringComparison.Ordinal));
            Assert.Contains(stopped, activity => activity.DisplayName.StartsWith("invoke_agent", StringComparison.Ordinal));
            string all = string.Join("\n", stopped.SelectMany(TextOf));
            Assert.DoesNotContain(PromptMarker, all);
            Assert.DoesNotContain(ArgumentMarker, all);
            Assert.DoesNotContain(ResultMarker, all);
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task Telemetry_file_for_the_tool_call_path_never_records_prompt_argument_or_result_text()
    {
        string folder = ScratchPaths.Unique("fleet-invoker-file-");
        try
        {
            using (FleetTelemetry.Configure("file", folder))
            {
                await RunProductionLikeTurnAsync();
            }

            string text = string.Concat(Directory.GetFiles(folder, "telemetry-*.jsonl").Select(File.ReadAllText));
            Assert.Contains("list_directory", text);
            Assert.DoesNotContain(PromptMarker, text);
            Assert.DoesNotContain(ArgumentMarker, text);
            Assert.DoesNotContain(ResultMarker, text);
            // The allow-list keeps identifiers and drops the static tool schema the framework puts on every model span.
            Assert.DoesNotContain("gen_ai.tool.definitions", text);
            Assert.DoesNotContain("gen_ai.tool.description", text);
            Assert.DoesNotContain("gen_ai.agent.description", text);
            Assert.Contains("gen_ai.operation.name", text);
            Assert.Contains("gen_ai.tool.name", text);
            Assert.Contains("fleet.tool", text);
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }
}
