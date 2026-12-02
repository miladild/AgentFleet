namespace AgentFleet;

/// <summary>
/// Routes for the checks the config panel runs before anything is saved: testing an MCP server's tools and
/// listing the models a machine offers.
/// </summary>
internal static partial class ConfigEndpoints
{
    // The checks the Config panel makes before anything is saved: a server's tools, and the models a machine offers.
    private static void MapCheckRoutes(WebApplication app, FleetOptions fleetOptions, ILoggerFactory loggerFactory)
    {
        MapMcpTestRoute(app, loggerFactory);
        MapModelListRoute(app, fleetOptions);
    }

    // Starts a server once and lists its tools, so the Config panel can check an entry before it is saved.
    // It runs the given command on this machine, which the tools already allow; RequestGuard keeps browsers
    // on other sites out.
    private static void MapMcpTestRoute(WebApplication app, ILoggerFactory loggerFactory)
    {
        var group = app.MapGroup("/api/mcp/test");
        group.MapPost("", async (McpTestRequest request, CancellationToken cancellationToken) =>
        {
            string name = string.IsNullOrWhiteSpace(request.Name) ? "test" : request.Name.Trim();
            FleetMcpServerConfig server = request.Server with { Type = (request.Server.Type ?? string.Empty).Trim().ToLowerInvariant() };
            string? problem = McpServerProblem(server);
            if (problem is not null)
            {
                return Results.BadRequest(new { error = problem });
            }

            McpTestResult result = await McpToolProvider.TestAsync(name, server, loggerFactory, cancellationToken);
            return Results.Json(result);
        });
    }

    private static string? McpServerProblem(FleetMcpServerConfig server) => server.Type switch
    {
        "stdio" when string.IsNullOrWhiteSpace(server.Command) => "A stdio server needs a command.",
        "http" when string.IsNullOrWhiteSpace(server.Url) => "An http server needs a URL.",
        "stdio" or "http" => null,
        _ => "Type must be stdio or http."
    };

    private static void MapModelListRoute(WebApplication app, FleetOptions fleetOptions)
    {
        var group = app.MapGroup("/api/fleet-config/models");
        group.MapGet("", async (string url, IHttpClientFactory httpClientFactory, CancellationToken cancellationToken) =>
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? endpoint) || endpoint.Scheme is not ("http" or "https"))
            {
                return Results.BadRequest(new { error = "url must be an absolute http(s) URL." });
            }

            if (NodeVisionMode.IsTurnedOffAt(fleetOptions.Nodes, endpoint))
            {
                return Results.BadRequest(new { error = NodeVisionMode.TurnedOffRefusal });
            }

            return await InstalledModelsResultAsync(endpoint, httpClientFactory, cancellationToken);
        });
    }

    /// <summary>The models a machine's Ollama lists at its tags address, sorted by name; a 502 when it cannot be read.</summary>
    private static async Task<IResult> InstalledModelsResultAsync(Uri endpoint, IHttpClientFactory httpClientFactory, CancellationToken cancellationToken)
    {
        Uri tagsEndpoint = OllamaAddress.Endpoint(OllamaAddress.RootOf(endpoint), OllamaAddress.TagsPath);

        using CancellationTokenSource timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(TimeSpan.FromSeconds(5));

        try
        {
            HttpClient client = httpClientFactory.CreateClient(FleetHealthMonitor.HttpClientName);
            using HttpResponseMessage response = await client.GetAsync(tagsEndpoint, timeoutSource.Token);
            if (!response.IsSuccessStatusCode)
            {
                return BadGateway($"HTTP {(int)response.StatusCode} from {tagsEndpoint}");
            }

            OllamaModelsResponse? tags = await response.Content.ReadFromJsonAsync<OllamaModelsResponse>(timeoutSource.Token);
            return Results.Json(new
            {
                models = (tags?.Models ?? [])
                    .Where(model => model.Name is not null)
                    .Select(model => new { name = model.Name, sizeBytes = model.Size })
                    .OrderBy(model => model.name, StringComparer.Ordinal)
            });
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            return BadGateway($"Could not reach {tagsEndpoint}: {exception.Message}");
        }
    }

    private static IResult BadGateway(string error) =>
        Results.Json(new { error }, statusCode: StatusCodes.Status502BadGateway);
}
