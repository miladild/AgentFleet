using System.Text.Json;
using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>A command tool as the model sees it: its own name, description and parameters.</summary>
internal sealed class CustomCommandTool(string name, FleetCustomToolConfig config) : AIFunction
{
    private readonly JsonElement _schema = CustomToolRunner.Schema(config);

    /// <summary>The name the model calls the tool by.</summary>
    public override string Name => name;

    /// <summary>The configured description, trimmed, as the model reads it.</summary>
    public override string Description => config.Description.Trim();

    /// <summary>The JSON schema of the parameters the model fills in.</summary>
    public override JsonElement JsonSchema => _schema;

    /// <summary>The configuration this tool was built from.</summary>
    public FleetCustomToolConfig Config => config;

    /// <summary>Runs the configured program with the model's argument values and returns its output as the reply.</summary>
    protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        Dictionary<string, string?> values = arguments.ToDictionary(pair => pair.Key, pair => CustomToolRunner.ValueOf(pair.Value), StringComparer.Ordinal);
        CustomToolResult result = await CustomToolRunner.RunAsync(config, values, cancellationToken);
        return result.Output;
    }
}
