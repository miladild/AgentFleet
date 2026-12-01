using System.Text.Json;
using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>A command tool as the model sees it: its own name, description and parameters.</summary>
internal sealed class CustomCommandTool(string name, FleetCustomToolConfig config) : AIFunction
{
    private readonly JsonElement _schema = CustomToolRunner.Schema(config);

    public override string Name => name;

    public override string Description => config.Description.Trim();

    public override JsonElement JsonSchema => _schema;

    public FleetCustomToolConfig Config => config;

    protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        Dictionary<string, string?> values = arguments.ToDictionary(pair => pair.Key, pair => CustomToolRunner.ValueOf(pair.Value), StringComparer.Ordinal);
        CustomToolResult result = await CustomToolRunner.RunAsync(config, values, cancellationToken);
        return result.Output;
    }
}
