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
        // "api" is the engine of the machine being checked, for the one kind a URL cannot tell apart: Junie Local serves /v1 like Ollama.
        group.MapGet("", async (string url, string? api, IHttpClientFactory httpClientFactory, CancellationToken cancellationToken) =>
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? endpoint) || endpoint.Scheme is not ("http" or "https"))
            {
                return Results.BadRequest(new { error = "url must be an absolute http(s) URL." });
            }

            using CancellationTokenSource lookupTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            lookupTimeout.CancelAfter(TimeSpan.FromSeconds(5));
            string? refused = await ModelListAddressPolicy.ProblemAsync(endpoint, fleetOptions.Nodes, ModelListAddressPolicy.SystemResolver, lookupTimeout.Token);
            if (refused is not null)
            {
                return Results.BadRequest(new { error = refused });
            }

            if (NodeVisionMode.IsTurnedOffAt(fleetOptions.Nodes, endpoint))
            {
                return Results.BadRequest(new { error = NodeVisionMode.TurnedOffRefusal });
            }

            return await InstalledModelsResultAsync(endpoint, httpClientFactory, cancellationToken, api, fleetOptions.Nodes);
        });
    }

    /// <summary>The name of the HTTP client for the model list check. It never follows a redirect, so the request cannot be sent on to another host.</summary>
    public const string ModelListClientName = "model-list";

    /// <summary>Registers the HTTP client for the model list check, with redirects switched off.</summary>
    /// <param name="services">The service collection to add the client to.</param>
    public static void AddModelListClient(IServiceCollection services) =>
        services.AddHttpClient(ModelListClientName, client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => MachineConnector.Shared.CreateHandler(allowAutoRedirect: false));

    /// <summary>
    /// The models a machine's Ollama lists at its tags address, sorted by name; a 502 when it cannot be read. For a Magnitude
    /// address (/inference/v1), or a machine whose api is "magnitude" or "junie", it is that server's own model list, by the names
    /// a node can use, with no sizes.
    /// </summary>
    /// <param name="endpoint">The machine's address.</param>
    /// <param name="httpClientFactory">Makes the client the list is read with.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <param name="api">The machine's api setting, when the caller knows it; the address alone cannot tell Junie Local from Ollama.</param>
    /// <param name="savedNodes">The machines in the config. A key an environment setting holds is sent only to this computer or to a
    /// machine of the same engine listed here at that host and port; with none given, only to this computer.</param>
    internal static async Task<IResult> InstalledModelsResultAsync(Uri endpoint, IHttpClientFactory httpClientFactory, CancellationToken cancellationToken,
        string? api = null, IReadOnlyList<FleetNodeDefinition>? savedNodes = null)
    {
        Uri tagsEndpoint = OllamaAddress.Endpoint(OllamaAddress.RootOf(endpoint), OllamaAddress.TagsPath);

        using CancellationTokenSource timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(TimeSpan.FromSeconds(5));

        string? engine = NodeApi.IsJunie(api) ? NodeApi.Junie
            : NodeApi.IsMagnitude(api) || NodeApi.IsMagnitudeAddress(endpoint) ? NodeApi.Magnitude
            : null;
        if (engine is not null)
        {
            return await EngineModelsResultAsync(endpoint, engine, httpClientFactory.CreateClient(ModelListClientName), savedNodes, timeoutSource.Token);
        }

        try
        {
            HttpClient client = httpClientFactory.CreateClient(ModelListClientName);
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

    // A Magnitude or Junie Local server's model list at the address its kind serves it under, with the key its kind takes. The reply
    // names the models only: the key is never in it. This route answers for any address a caller names, so the key goes only where
    // the fleet already sends it (see MayCarryKey) and never to an address nobody saved.
    private static async Task<IResult> EngineModelsResultAsync(Uri endpoint, string engine, HttpClient client,
        IReadOnlyList<FleetNodeDefinition>? savedNodes, CancellationToken cancellationToken)
    {
        Uri modelsEndpoint = new(endpoint.GetLeftPart(UriPartial.Authority) + NodeApi.PathFor(engine) + "/models");
        bool withKey = MayCarryKey(endpoint, engine, savedNodes);
        try
        {
            using HttpRequestMessage request = new(HttpMethod.Get, modelsEndpoint);
            if (withKey)
            {
                NodeApi.WithKey(request, engine);
            }

            using HttpResponseMessage response = await client.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return BadGateway(response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden
                    ? $"HTTP {(int)response.StatusCode} from {modelsEndpoint}: {NodeApi.LabelOf(engine)} asks for a key. {(withKey ? NodeApi.KeyAdvice(engine) : KeyOnlyToSavedMachines)}"
                    : $"HTTP {(int)response.StatusCode} from {modelsEndpoint}");
            }

            IReadOnlyList<EngineModels.Entry> entries = EngineModels.Parse(await response.Content.ReadFromJsonAsync<EngineModels.ModelsReply>(cancellationToken));
            return Results.Json(new
            {
                models = entries
                    .Select(entry => new { name = entry.Name, sizeBytes = 0L })
                    .OrderBy(model => model.name, StringComparer.Ordinal)
            });
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or OperationCanceledException || EngineModels.IsReadFailure(exception))
        {
            return BadGateway($"Could not read the model list at {modelsEndpoint}: {exception.Message}");
        }
    }

    // What the owner is told when a server asked for a key that this check did not send, because the address is not one the fleet
    // already uses for that engine.
    private const string KeyOnlyToSavedMachines =
        "The fleet sends its key only to this computer or to a machine already saved with this address: save the machine, then check again.";

    // The key an environment setting holds goes to this computer, or to a machine of the same engine that the config already names
    // at that host and port. This route takes any address a caller types, so it never hands the key to one nobody saved.
    private static bool MayCarryKey(Uri endpoint, string engine, IReadOnlyList<FleetNodeDefinition>? savedNodes) =>
        NodeApi.IsThisComputer(endpoint.Host) ||
        (savedNodes ?? []).Any(node => (engine == NodeApi.Junie ? node.IsJunie : node.IsMagnitude) &&
            string.Equals(node.OpenAiEndpoint.IdnHost, endpoint.IdnHost, StringComparison.OrdinalIgnoreCase) &&
            node.OpenAiEndpoint.Port == endpoint.Port);

    private static IResult BadGateway(string error) =>
        Results.Json(new { error }, statusCode: StatusCodes.Status502BadGateway);
}
