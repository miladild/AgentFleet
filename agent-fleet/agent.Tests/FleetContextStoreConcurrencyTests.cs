namespace AgentFleet.Tests;

public sealed class FleetContextStoreConcurrencyTests : ContextTestBase
{
    [Fact]
    public async Task Writers_and_readers_at_the_same_time_never_fail_or_lose_an_event()
    {
        string id = NewContextId();
        Store.EnsureContext(id, "busy");
        const int writers = 6;
        const int eventsEach = 150;
        var errors = new System.Collections.Concurrent.ConcurrentQueue<Exception>();
        using var stop = new CancellationTokenSource();

        Task[] readers = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    Store.ListContexts();
                    Store.RecentEvents(id, 50);
                    ContextAssembler.Assemble(Store, new ContextAssemblyRequest(id));
                    Store.ListSessions();
                }
                catch (Exception exception)
                {
                    errors.Enqueue(exception);
                }
            }
        })).ToArray();

        Task[] writing = Enumerable.Range(0, writers).Select(w => Task.Run(() =>
        {
            for (int i = 0; i < eventsEach; i++)
            {
                try
                {
                    Store.AppendEvent(id, FleetContextEventKind.ToolCall, new { name = "w" + w, i });
                    if (i % 25 == 0)
                    {
                        Store.UpsertMessages(id, "busy", Messages(($"m{w}-{i}", "user", $"message {w} {i}")));
                    }
                }
                catch (Exception exception)
                {
                    errors.Enqueue(exception);
                }
            }
        })).ToArray();

        await Task.WhenAll(writing);
        stop.Cancel();
        await Task.WhenAll(readers);

        Assert.Empty(errors);
        Assert.Equal(writers * eventsEach, Store.AllEvents(id).Count(e => e.Kind == FleetContextEventKind.ToolCall));
    }
}
