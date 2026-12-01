using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace AgentFleet;

internal sealed partial class FleetConfigStore
{
    private FleetConfig ReadConfigFile()
    {
        FleetConfig? loaded;
        try
        {
            string text = File.ReadAllText(_path);
            loaded = JsonSerializer.Deserialize<FleetConfig>(text, SerializerOptions);
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException($"{_path} exists but is not valid JSON.", exception);
        }

        if (loaded is null)
        {
            throw new InvalidOperationException($"{_path} exists but parsed to null.");
        }

        return loaded;
    }

    // Another process can hold the file open for a moment after a save, for example a virus scanner. Allowing its read,
    // write and delete access keeps that from failing the read; only a process that refuses reads still blocks it.
    private string ReadVersion()
    {
        using FileStream file = new(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant()[..16];
    }

    private void WriteAtomically(FleetConfig config)
    {
        string directory = Path.GetDirectoryName(_path)!;
        string temporary = Path.Combine(directory, $".{Path.GetFileName(_path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(config, SerializerOptions));
            if (File.Exists(_path))
            {
                string timestamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                File.Copy(_path, $"{_path}.{timestamp}.bak", overwrite: true);
                PruneBackups(directory);
            }

            _replaceFile(temporary, _path);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private void PruneBackups(string directory)
    {
        foreach (string oldBackup in Directory.EnumerateFiles(directory, $"{Path.GetFileName(_path)}.*.bak")
                     .OrderByDescending(path => Path.GetFileName(path), StringComparer.Ordinal)
                     .Skip(10))
        {
            File.Delete(oldBackup);
        }
    }
}
