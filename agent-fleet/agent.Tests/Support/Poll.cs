namespace AgentFleet.Tests;

/// <summary>Waits for something that background work brings about and that offers nothing to await.</summary>
internal static class Poll
{
    /// <summary>Asks again every few milliseconds until the answer is yes, and fails the test after ten seconds.</summary>
    /// <param name="happened">Whether it has happened.</param>
    public static async Task UntilAsync(Func<Task<bool>> happened)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!await happened())
        {
            await Task.Delay(10, limit.Token);
        }
    }
}
