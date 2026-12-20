namespace AgentFleet;

/// <summary>The machines view: every machine with its graphics card, memory and installed models.</summary>
internal static class MachineEndpoints
{
    /// <summary>
    /// Maps GET /api/machines. It takes no address or command: the machines come from the saved config only. With refresh=true
    /// the hardware is read again (a reading already running is reused).
    /// </summary>
    public static void Map(IEndpointRouteBuilder app, MachineInventory inventory)
    {
        app.MapGroup("/api/machines").MapGet("", async (bool? refresh, CancellationToken cancellationToken) =>
            Results.Json(await inventory.ReadAsync(refresh == true, cancellationToken)));
    }
}
