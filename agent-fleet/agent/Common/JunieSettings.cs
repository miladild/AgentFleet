using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// Junie Local's own server settings file, which holds the key its gateway asks for and the port it listens on. The fleet reads
/// only those two, only to reach a Junie Local server on this computer, and passes the key on to nothing but that request: it is
/// never logged, returned by an endpoint, written to the config file or sent to another host or another port (see NodeApi.KeyFor).
/// The reading is kept until the file changes.
/// </summary>
internal static class JunieSettings
{
    /// <summary>The port Junie Local's gateway listens on when its settings file does not name one.</summary>
    public const int DefaultPort = 19239;

    private sealed record Reading(string Path, DateTime WrittenUtc, string? Key, int Port);

    private static volatile Reading? _last;

    /// <summary>The settings file: the one FLEET_JUNIE_SETTINGS names, or Junie Local's usual place in this user's profile.</summary>
    public static string PathToFile() =>
        Environment.GetEnvironmentVariable(NodeApi.JunieSettingsVariable)?.Trim() is { Length: > 0 } named
            ? named
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share", "junie-local", "server-config.json");

    /// <summary>
    /// The gateway key in the settings file for a server on this computer at this port, or null when the file is missing, has no
    /// key, cannot be read, or says the gateway listens on another port: the key is for the gateway and for nothing else that
    /// happens to listen on this computer.
    /// </summary>
    /// <param name="port">The port the request goes to.</param>
    public static string? KeyForPort(int port) => Read() is { Key: { } key } reading && reading.Port == port ? key : null;

    /// <summary>
    /// The port the settings file says the gateway listens on (the usual one when it names none), or null when the file is missing,
    /// cannot be read or names a port that is not valid. The fleet starts the gateway only for a machine at this port, so that it
    /// never starts a program for a server that is not the gateway the settings belong to.
    /// </summary>
    public static int? GatewayPort() => Read() is { Port: > 0 } reading ? reading.Port : null;

    private static Reading? Read()
    {
        string path = PathToFile();
        try
        {
            DateTime written = File.GetLastWriteTimeUtc(path);
            if (_last is { } last && last.Path == path && last.WrittenUtc == written)
            {
                return last;
            }

            (string? key, int port) = ReadSettings(path);
            Reading reading = new(path, written, key, port);
            _last = reading;
            return reading;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
        {
            // Not kept: the next request tries the file again, so a file that was only busy is read when it is free. Meanwhile the
            // last good reading of this same file stands, so a file that is open for writing at that moment does not leave one
            // request without its key.
            return _last is { } last && last.Path == path ? last : null;
        }
    }

    /// <summary>
    /// The key and the port in the file. No port in it means the gateway's usual one; a port that is not a whole number from 1 to
    /// 65535 leaves the key unused, since it is then not known where the gateway is. A file with no key still gives its port.
    /// </summary>
    private static (string? Key, int Port) ReadSettings(string path)
    {
        if (!File.Exists(path))
        {
            return (null, 0);
        }

        // Read as text, not as bytes: a file saved with a byte-order mark (which some editors and PowerShell add) would otherwise
        // not parse, and the fleet would send the gateway no key without saying why.
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            return (null, 0);
        }

        int port = DefaultPort;
        if (root.TryGetProperty("port", out JsonElement named))
        {
            port = named.ValueKind == JsonValueKind.Number && named.TryGetInt32(out int number) && number is >= 1 and <= 65535 ? number : 0;
        }

        string? key = root.TryGetProperty("api_key", out JsonElement value) && value.ValueKind == JsonValueKind.String &&
                      value.GetString()?.Trim() is { Length: > 0 } text
            ? text
            : null;
        return port == 0 ? (null, 0) : (key, port);
    }
}
