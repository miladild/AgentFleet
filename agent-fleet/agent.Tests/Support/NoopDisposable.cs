namespace AgentFleet.Tests;

/// <summary>A disposable that does nothing, for fakes whose scope or lease has no effect in the test.</summary>
internal sealed class NoopDisposable : IDisposable
{
    public static readonly NoopDisposable Instance = new();

    private NoopDisposable()
    {
    }

    public void Dispose()
    {
    }
}
