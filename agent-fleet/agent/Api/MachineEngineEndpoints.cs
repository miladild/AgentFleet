namespace AgentFleet;

/// <summary>What the machine engine routes read and act through.</summary>
/// <param name="Control">Starts a machine's engine, and says whether it can.</param>
/// <param name="Options">The configured machines. A request can name only one of these.</param>
/// <param name="Health">The health checks, which look at a machine again after its engine was started.</param>
/// <param name="Logger">Where each start is logged: one sentence that holds no key, path or address.</param>
internal sealed record MachineEngineServices(EngineControl Control, FleetOptions Options, FleetHealthMonitor Health, ILogger Logger);

/// <summary>
/// Starting a machine's engine from the machines list, which is the only way the fleet ever starts one. A request names a
/// configured machine and nothing else: its body and query are not read, and nothing in it chooses what runs, so no request can
/// start another program or point the fleet at another place (see JunieLauncher for what is run, and where it is found).
/// </summary>
internal static class MachineEngineEndpoints
{
    /// <summary>
    /// Maps GET and POST /api/machines/{name}/engine. GET says whether the fleet can start that machine's engine now, as
    /// { canStart, version }: the version is a plain number such as 0.4.6, never a path. POST starts it and waits until it answers or
    /// the wait is over: 200 { started, message } when it answers, 409 { error } when the fleet may not start it (nothing was run),
    /// 502 { error } when it was run and did not come up. A page that is closed meanwhile does not stop a start whose program was run: its
    /// outcome is then only logged. A name that is not a configured machine is a 404.
    /// </summary>
    /// <param name="app">Where the routes are added.</param>
    /// <param name="services">What the routes read and act through.</param>
    public static void Map(IEndpointRouteBuilder app, MachineEngineServices services)
    {
        RouteGroupBuilder group = app.MapGroup("/api/machines");

        group.MapGet("{name}/engine", async (string name, CancellationToken cancellationToken) =>
        {
            if (!services.Options.TryGetNode(name, out FleetNodeDefinition? node))
            {
                return NoSuchMachine();
            }

            // A gateway that already answers has nothing to start.
            EngineStartInfo info = services.Control.Describe(node);
            bool canStart = info.CanStart && !await services.Control.AnswersAsync(node, cancellationToken);
            return Results.Json(new { canStart, version = info.Version });
        });

        group.MapPost("{name}/engine", async (string name, CancellationToken cancellationToken) =>
        {
            if (!services.Options.TryGetNode(name, out FleetNodeDefinition? node))
            {
                return NoSuchMachine();
            }

            EngineStartResult result = await services.Control.StartAsync(node, cancellationToken, whenLeftAlone: outcome => Record(services, outcome));
            Record(services, result);
            if (result.Outcome == EngineStartResult.Started)
            {
                return Results.Json(new { started = true, message = result.Message });
            }

            return result.Outcome == EngineStartResult.Refused
                ? Results.Conflict(new { error = result.Message })
                : Results.Json(new { error = result.Message }, statusCode: StatusCodes.Status502BadGateway);
        });
    }

    private static void Record(MachineEngineServices services, EngineStartResult result)
    {
        services.Logger.LogInformation("From the machines list: {Outcome}", result.Message);
        if (result.Outcome == EngineStartResult.Started)
        {
            // The machine was down a moment ago: its next status read looks again instead of reusing that.
            services.Health.Forget();
        }
    }

    private static IResult NoSuchMachine() => Results.NotFound(new { error = "No machine has that name." });
}
