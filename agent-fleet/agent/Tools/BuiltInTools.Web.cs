using System.ComponentModel;
using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>
/// The built-in tools, one file per group. This part builds the tools that reach the public internet and the hub's HTTP
/// client.
/// </summary>
internal static partial class BuiltInTools
{
    // Tools that reach the public internet and the hub's HTTP client.
    private static Dictionary<string, AITool> CreateWebTools(
        Dictionary<string, string> toolDescriptions,
        FleetConfigStore fleetConfigStore,
        IHttpClientFactory httpClientFactory,
        ILoggerFactory loggerFactory)
    {
        Microsoft.Extensions.Logging.ILogger webLogger = loggerFactory.CreateLogger("AgentFleet.Web");

        AITool webSearchTool = AIFunctionFactory.Create(
            (string query, int? maxResults = null, CancellationToken cancellationToken = default) =>
                WebTools.SearchWebAsync(query, maxResults, httpClientFactory, webLogger, cancellationToken),
            name: "web_search",
            description: toolDescriptions["web_search"]);

        AITool webFetchTool = AIFunctionFactory.Create(
            (string url, CancellationToken cancellationToken) =>
                WebTools.FetchUrlAsync(url, fleetConfigStore.Current, webLogger, cancellationToken),
            name: "web_fetch",
            description: toolDescriptions["web_fetch"]);
        AITool httpRequestTool = AIFunctionFactory.Create(
            async (string url, string? method = null, [Description("Optional, one \"Name: value\" per line")] string? headers = null, string? body = null, CancellationToken cancellationToken = default) =>
                WorkerWorkspaceContext.Current is not null
                    ? "Error: http_request originates on the hub and is unavailable during worker plan steps. Use run_command for requests from the selected worker."
                    : await ProjectTools.HttpRequestAsync(new HttpToolRequest(url, method, headers, body), httpClientFactory, webLogger, cancellationToken),
            name: "http_request",
            description: toolDescriptions["http_request"]);
        return new Dictionary<string, AITool>(StringComparer.Ordinal)
        {
            ["web_search"] = webSearchTool,
            ["web_fetch"] = webFetchTool,
            ["http_request"] = httpRequestTool,
        };
    }
}
