namespace AgentFleet;

/// <summary>
/// One value that flows with the current async call chain. Push makes a value current, and Suspend clears it, until the returned
/// scope is disposed; disposing restores the value that was current before. Each instance has its own AsyncLocal, so scopes of
/// different instances never see each other's values.
/// </summary>
/// <typeparam name="T">The type of the ambient value.</typeparam>
internal sealed class AmbientScope<T> where T : class
{
    private readonly AsyncLocal<T?> _value = new AsyncLocal<T?>();

    /// <summary>The value made current by the innermost open scope, or null when none is open.</summary>
    internal T? Current => _value.Value;

    /// <summary>Makes the value current until the returned scope is disposed.</summary>
    /// <param name="value">The value to make current.</param>
    /// <returns>A scope that restores the previous value when disposed.</returns>
    internal IDisposable Push(T value)
    {
        T? previous = _value.Value;
        _value.Value = value;
        return new Restore(_value, previous);
    }

    /// <summary>Clears the current value until the returned scope is disposed, so nothing sees the value outside it.</summary>
    /// <returns>A scope that restores the previous value when disposed.</returns>
    internal IDisposable Suspend()
    {
        T? previous = _value.Value;
        _value.Value = null;
        return new Restore(_value, previous);
    }

    private sealed class Restore(AsyncLocal<T?> value, T? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            value.Value = previous;
            _disposed = true;
        }
    }
}
