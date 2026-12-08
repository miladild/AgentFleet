namespace AgentFleet;

/// <summary>
/// The HTTP API tool for local models. Same posture as the other hub tools: no allowlist and no approval step, by the owner's
/// choice. The project overview, move and delete are file tools (<see cref="FileTools"/>), shared with the workers.
/// </summary>
internal static partial class ProjectTools
{
    private const int MaxResponseCharacters = 20_000;
}
