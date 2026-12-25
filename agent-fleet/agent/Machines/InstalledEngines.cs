namespace AgentFleet;

/// <summary>
/// The one-model engines that run on this computer without being asked by the fleet: installed here, listening, and possibly named by no
/// machine. Magnitude, for example, can be started again by a scheduled task after a restart. Each holds the graphics card like a listed one.
/// Strata is not looked for: its usual port is one that many other programs use too, so what listens there may be something else.
/// </summary>
internal static class InstalledEngines
{
    /// <summary>The engines that listen on this computer now, as machines the graphics-card guard can ask to unload.</summary>
    /// <param name="isListening">Whether a program on this computer listens on a port.</param>
    /// <param name="findMagnitude">The full path of Magnitude's program, or null when it is not installed. Asked only when its port is in use.</param>
    public static IReadOnlyList<FleetNodeDefinition> Listening(Func<int, bool> isListening, Func<string?> findMagnitude)
    {
        var engines = new List<FleetNodeDefinition>();
        if (isListening(NodeApi.MagnitudePort) && findMagnitude() is not null)
        {
            engines.Add(Engine(NodeApi.Magnitude, NodeApi.MagnitudePort));
        }

        // Junie Local's settings file is where the fleet reads its port and key anyway; without one it is not installed here.
        if (JunieSettings.GatewayPort() is { } port && isListening(port))
        {
            engines.Add(Engine(NodeApi.Junie, port));
        }

        return engines;
    }

    /// <summary>An engine at a port of this computer, as a machine that no configuration names.</summary>
    /// <param name="api">The kind of engine.</param>
    /// <param name="port">Its port.</param>
    internal static FleetNodeDefinition Engine(string api, int port) =>
        new($"installed-{api}", new UriBuilder(Uri.UriSchemeHttp, "127.0.0.1", port, NodeApi.PathFor(api)).Uri, Model: string.Empty,
            "An engine on this computer that no machine uses", Tier: null, Vision: false, Fallback: false, Api: api);
}
