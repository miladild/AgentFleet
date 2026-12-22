namespace AgentFleet;

/// <summary>Where an Ollama machine's native API lives, from any of the forms people and the config use.</summary>
internal static class OllamaAddress
{
    /// <summary>The path of Ollama's version call, relative to the API root.</summary>
    public const string VersionPath = "api/version";

    /// <summary>The path of Ollama's model list call, relative to the API root.</summary>
    public const string TagsPath = "api/tags";

    /// <summary>The path of Ollama's call that lists the models it has loaded, with the memory each holds, relative to the API root.</summary>
    public const string LoadedPath = "api/ps";

    /// <summary>The path of Ollama's generate call (with keep_alive 0 it unloads a model), relative to the API root.</summary>
    public const string GeneratePath = "api/generate";

    /// <summary>"http://host:11434/v1", "http://host:11434" or "host" become the machine's API root.</summary>
    public static bool TryGetRoot(string? address, out Uri root)
    {
        // Placeholder only: callers read root after a true result, and every true path assigns it below.
        root = null!;
        string value = (address ?? string.Empty).Trim();
        if (value.Length == 0)
        {
            return false;
        }

        if (!value.Contains("://", StringComparison.Ordinal))
        {
            value = "http://" + value;
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("http" or "https") ||
            string.IsNullOrEmpty(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        // Same rule as the web UI: plain http with no port means Ollama's own port.
        int port = uri.IsDefaultPort ? (uri.Scheme == "http" ? 11434 : -1) : uri.Port;
        root = new UriBuilder(uri.Scheme, uri.Host, port, "/").Uri;
        return true;
    }

    /// <summary>The scheme, host and port of any address, with the path set to "/" and nothing else kept.</summary>
    public static Uri RootOf(Uri address) =>
        new UriBuilder(address.Scheme, address.Host, address.IsDefaultPort ? -1 : address.Port, "/").Uri;

    /// <summary>The address of one Ollama path under the API root.</summary>
    public static Uri Endpoint(Uri root, string path) => new(root, path);

    /// <summary>True for this machine's own addresses: the ones a hub's local Ollama answers on.</summary>
    public static bool IsThisMachine(Uri root) =>
        root.IsLoopback ||
        string.Equals(root.Host, Environment.MachineName, StringComparison.OrdinalIgnoreCase) ||
        HubNetwork.LocalAddresses().Contains(root.Host, StringComparer.OrdinalIgnoreCase);
}
