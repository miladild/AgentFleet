using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace AgentFleet;

/// <summary>
/// Reads and writes a JSON state file. A missing file reads as null. A file that cannot be read or parsed is logged and also
/// reads as null, so the caller starts without it instead of failing.
/// </summary>
internal static class JsonFile
{
    /// <summary>
    /// Reads and deserializes <paramref name="path"/>. Returns null when the file is missing, unreadable or not valid JSON; the last two
    /// cases are logged as a warning that names <paramref name="what"/>.
    /// </summary>
    /// <typeparam name="T">The type the file holds.</typeparam>
    /// <param name="path">The file to read.</param>
    /// <param name="options">The serializer options, or null for the defaults.</param>
    /// <param name="logger">Receives the warning when the file cannot be read.</param>
    /// <param name="what">What the file holds, for the warning text, for example "the model-results notice history".</param>
    /// <returns>The value in the file, or null.</returns>
    internal static T? TryRead<T>(string path, JsonSerializerOptions? options, ILogger logger, string what)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), options) : default;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogWarning(exception, "Could not read {What}.", what);
            return default;
        }
    }

    /// <summary>Serializes <paramref name="value"/> and writes it atomically to <paramref name="path"/>.</summary>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <param name="path">The file to write.</param>
    /// <param name="value">The value to store.</param>
    /// <param name="options">The serializer options.</param>
    /// <param name="write">The write options, such as flushing and retries; null for a plain atomic write.</param>
    internal static void Write<T>(string path, T value, JsonSerializerOptions? options, AtomicWrite? write = null)
    {
        AtomicFile.WriteAllText(path, JsonSerializer.Serialize(value, options), write);
    }
}
