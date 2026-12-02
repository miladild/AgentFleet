using Microsoft.Extensions.Logging;

namespace AgentFleet.Tests;

/// <summary>
/// A logger that keeps every entry it is given, so a test can assert on what was logged and at which level.
/// </summary>
internal sealed class RecordingLogger : ILogger
{
    /// <summary>Every logged entry in the order it was written, with its level and formatted message.</summary>
    public List<(LogLevel Level, string Message)> Entries { get; } = [];

    /// <summary>The formatted message of every entry, at any level.</summary>
    public List<string> Messages => Entries.Select(entry => entry.Message).ToList();

    /// <summary>The formatted message of every warning entry.</summary>
    public List<string> Warnings => Entries.Where(entry => entry.Level == LogLevel.Warning).Select(entry => entry.Message).ToList();

    /// <summary>Every entry as a level and a text, for assertions that name the text property.</summary>
    public List<(LogLevel Level, string Text)> Logged => Entries.Select(entry => (entry.Level, Text: entry.Message)).ToList();

    /// <summary>Scopes are not needed by any test, so none is kept.</summary>
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    /// <summary>Every level is enabled so that each write reaches the test.</summary>
    public bool IsEnabled(LogLevel logLevel) => true;

    /// <summary>Stores the level and the formatted text of one write.</summary>
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        Entries.Add((logLevel, formatter(state, exception)));
}

/// <summary>
/// A logger whose every write fails, the way a broken logging pipeline does, so a test can check that the code
/// around a log call still behaves when logging itself throws.
/// </summary>
internal sealed class ThrowingLogger : ILogger
{
    /// <summary>Scopes are not needed by any test, so none is kept.</summary>
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    /// <summary>Every level is enabled so that each write reaches the failing path.</summary>
    public bool IsEnabled(LogLevel logLevel) => true;

    /// <summary>Always throws, whatever the level or message.</summary>
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        throw new InvalidOperationException("The log sink failed.");
}
