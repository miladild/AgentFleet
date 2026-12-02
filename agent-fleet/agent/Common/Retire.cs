namespace AgentFleet;

/// <summary>
/// Disposes an object after a delay, so a request that is still using it can finish first. The caller
/// does not wait for the delay: the disposal runs on a background task.
/// </summary>
internal static class Retire
{
    /// <summary>Disposes <paramref name="item"/> after <paramref name="delay"/> on a background task.</summary>
    /// <param name="item">The object to dispose once the delay has passed.</param>
    /// <param name="delay">How long to wait before disposing.</param>
    /// <remarks>
    /// An exception thrown by <c>Dispose</c> is not caught here. It ends the background task and goes
    /// unobserved, as it did before the disposals were shared.
    /// </remarks>
    internal static void Later(IDisposable item, TimeSpan delay) =>
        _ = Task.Run(async () =>
        {
            await Task.Delay(delay);
            item.Dispose();
        });

    /// <summary>Disposes <paramref name="item"/> asynchronously after <paramref name="delay"/> on a background task.</summary>
    /// <param name="item">The object to dispose once the delay has passed.</param>
    /// <param name="delay">How long to wait before disposing.</param>
    /// <remarks>
    /// An exception thrown by <c>DisposeAsync</c> is not caught here. It ends the background task and goes
    /// unobserved, as it did before the disposals were shared.
    /// </remarks>
    internal static void Later(IAsyncDisposable item, TimeSpan delay) =>
        _ = Task.Run(async () =>
        {
            await Task.Delay(delay);
            await item.DisposeAsync();
        });
}
