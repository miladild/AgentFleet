using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>A file that a model's manifest names and that is not in Ollama's model folder: the kind of file it is.</summary>
/// <param name="MediaType">The manifest's name for the kind of file, such as the one for the model's weights.</param>
internal sealed record MissingModelFile(string MediaType)
{
    /// <summary>True when the missing file is the model's weights, which no model can load without.</summary>
    public bool IsWeights => string.Equals(MediaType, OllamaModelFiles.WeightsMediaType, StringComparison.Ordinal);
}

/// <summary>
/// Reads Ollama's own model folder to tell whether a model that Ollama lists can really be loaded. Ollama's model list comes from the
/// manifests alone, so a download that was cut short, or a file that was deleted afterwards, still shows as a model that is there;
/// loading it then fails with "not found". A manifest names each file the model needs (its weights, template, settings) by a digest,
/// and each file is a blob in the folder under that digest. Only a folder on this computer can be read.
/// </summary>
internal static partial class OllamaModelFiles
{
    /// <summary>The kind of file in a manifest that holds a model's weights.</summary>
    public const string WeightsMediaType = "application/vnd.ollama.image.model";

    // Ollama's own defaults for a model name that leaves a part out.
    private const string DefaultHost = "registry.ollama.ai";
    private const string DefaultNamespace = "library";
    private const string DefaultTag = "latest";

    // The manifest folder of the older Ollama layout, and the newer one, which names the default registry by its other address.
    private const string ManifestFolder = "manifests";
    private const string NewerManifestFolder = "manifests-v2";
    private const string NewerDefaultHost = "ollama.com";

    // The setting that moves Ollama's model folder.
    private const string FolderSetting = "OLLAMA_MODELS";

    // A manifest is a few kilobytes; a much larger file is not one.
    private const long LargestManifest = 1024 * 1024;

    [GeneratedRegex("^sha256:[0-9a-f]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex DigestPattern();

    /// <summary>
    /// The folder Ollama keeps its models in on this computer: the one its OLLAMA_MODELS setting names, else .ollama/models in the
    /// user's profile. Null when there is no such folder.
    /// </summary>
    public static string? DefaultFolder()
    {
        string? chosen = Environment.GetEnvironmentVariable(FolderSetting)?.Trim();
        string folder = string.IsNullOrEmpty(chosen)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ollama", "models")
            : chosen;
        return Directory.Exists(folder) ? folder : null;
    }

    /// <summary>
    /// The files of a model that its manifest names and the folder does not hold: empty when the model is whole. Null when nothing can
    /// be said: the name is not one that maps to a manifest, there is no manifest, or no manifest can be read. Ollama keeps manifests in
    /// two folders, the older one and a newer one that models made by a recent Ollama are in, and a model may be in both; the model
    /// counts as whole when any manifest of it finds every file there, so a stale copy of a manifest never reports a working model as
    /// broken, and the files of the newer manifest are named when every manifest finds one missing.
    /// </summary>
    /// <param name="folder">Ollama's model folder.</param>
    /// <param name="model">The model's name as Ollama is asked for it, such as "name", "name:tag" or "namespace/name:tag".</param>
    public static IReadOnlyList<MissingModelFile>? MissingFiles(string folder, string model)
    {
        IReadOnlyList<MissingModelFile>? incomplete = null;
        foreach (string manifest in ManifestPaths(folder, model))
        {
            if (!File.Exists(manifest) || MissingFromManifest(folder, manifest) is not { } missing)
            {
                continue;
            }

            if (missing.Count == 0)
            {
                return missing;
            }

            incomplete ??= missing;
        }

        return incomplete;
    }

    // The files one manifest names that the folder does not hold; null when the manifest cannot be trusted or read.
    private static IReadOnlyList<MissingModelFile>? MissingFromManifest(string folder, string manifest)
    {
        try
        {
            if (new FileInfo(manifest).Length > LargestManifest)
            {
                return null;
            }

            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(manifest));
            var named = new List<(string MediaType, string Digest)>();
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                (document.RootElement.TryGetProperty("config", out JsonElement config) && !Collect(config, named)))
            {
                return null;
            }

            if (document.RootElement.TryGetProperty("layers", out JsonElement layers))
            {
                if (layers.ValueKind != JsonValueKind.Array || !layers.EnumerateArray().All(layer => Collect(layer, named)))
                {
                    return null;
                }
            }

            return named.Count == 0
                ? null
                : [.. named.Where(file => !File.Exists(BlobPath(folder, file.Digest))).Select(file => new MissingModelFile(file.MediaType))];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    // Adds the file an entry of the manifest names; false when the entry is not one (no digest of the form Ollama writes), since a
    // digest that is anything else must never be turned into a path.
    private static bool Collect(JsonElement entry, List<(string MediaType, string Digest)> named)
    {
        if (entry.ValueKind != JsonValueKind.Object ||
            !entry.TryGetProperty("digest", out JsonElement digest) || digest.ValueKind != JsonValueKind.String ||
            digest.GetString() is not { } text || !DigestPattern().IsMatch(text))
        {
            return false;
        }

        string mediaType = entry.TryGetProperty("mediaType", out JsonElement kind) && kind.ValueKind == JsonValueKind.String ? kind.GetString() ?? string.Empty : string.Empty;
        named.Add((mediaType, text));
        return true;
    }

    // A file in the blobs folder is named by its digest with the colon turned into a dash.
    private static string BlobPath(string folder, string digest) => Path.Combine(folder, "blobs", digest.Replace(':', '-'));

    /// <summary>
    /// Where the manifest of a model is under Ollama's model folder in the older layout: manifests, then the host, the namespace, the
    /// name and the tag. A part the name leaves out is Ollama's default. Null for a name that is empty or has a part that could leave
    /// the folder.
    /// </summary>
    /// <param name="folder">Ollama's model folder.</param>
    /// <param name="model">The model's name.</param>
    internal static string? ManifestPath(string folder, string model) =>
        NameParts(model) is { } parts ? Path.Combine([folder, ManifestFolder, .. parts]) : null;

    /// <summary>
    /// Where the manifests of a model may be, the newer folder first and then the older one: the same host, namespace, name and tag,
    /// with the default registry named by its other address in the newer folder. Empty for a name that is empty or has a part that
    /// could leave the folder.
    /// </summary>
    /// <param name="folder">Ollama's model folder.</param>
    /// <param name="model">The model's name.</param>
    internal static IReadOnlyList<string> ManifestPaths(string folder, string model)
    {
        if (NameParts(model) is not { } parts)
        {
            return [];
        }

        string newerHost = string.Equals(parts[0], DefaultHost, StringComparison.Ordinal) ? NewerDefaultHost : parts[0];
        return
        [
            Path.Combine([folder, NewerManifestFolder, newerHost, .. parts[1..]]),
            Path.Combine([folder, ManifestFolder, .. parts])
        ];
    }

    // The host, namespace, name and tag of a model name, with Ollama's defaults for what it leaves out; null when a part is not safe
    // to use as a folder or file name.
    private static string[]? NameParts(string model)
    {
        string text = model.Trim();
        string tag = DefaultTag;
        int colon = text.LastIndexOf(':');
        if (colon > text.LastIndexOf('/'))
        {
            tag = text[(colon + 1)..];
            text = text[..colon];
        }

        string[] parts = text.Split('/');
        (string host, string space, string name) = parts.Length switch
        {
            1 => (DefaultHost, DefaultNamespace, parts[0]),
            2 => (DefaultHost, parts[0], parts[1]),
            3 => (parts[0], parts[1], parts[2]),
            _ => (string.Empty, string.Empty, string.Empty)
        };

        string[] segments = [host, space, name, tag];
        return segments.All(IsSafeSegment) ? segments : null;
    }

    // One part of a name, as a folder or file name: not empty, no dots-only, no separators, no drive or stream colon, no control characters.
    private static bool IsSafeSegment(string segment) =>
        segment.Length > 0 && segment.Trim('.').Length > 0 &&
        segment.IndexOfAny([.. Path.GetInvalidFileNameChars(), '/', '\\', ':']) < 0;
}
