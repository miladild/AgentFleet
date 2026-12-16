using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>The newest unsloth release and the unsloth_zoo release it runs with.</summary>
internal sealed record RuntimeReleases(string Unsloth, string UnslothZoo);

/// <summary>
/// Looks up the newest releases on PyPI through its JSON API. Only an explicit check asks, never a poll. An unsloth release
/// counts when it is a plain release with at least one file that is not yanked. The unsloth_zoo release is the newest one
/// that meets the unsloth_zoo requirement of that unsloth release.
/// </summary>
internal sealed class PyPiReleases
{
    private const string Root = "https://pypi.org/pypi/";
    private const string ZooName = "unsloth_zoo";
    private static readonly Regex NameAtStart = new(@"^[A-Za-z0-9][A-Za-z0-9._-]*", RegexOptions.CultureInvariant);
    private static readonly Regex Constraint = new(@"^(>=|<=|==|!=|>|<)([0-9][0-9.]*)$", RegexOptions.CultureInvariant);

    private readonly HttpClient _http;

    /// <summary>Creates the lookup over an HTTP client (a fake in the tests).</summary>
    public PyPiReleases(HttpClient http)
    {
        _http = http;
    }

    /// <summary>
    /// The newest unsloth release and the unsloth_zoo release it needs. Throws a 502 failure when PyPI cannot be reached or
    /// its answer cannot be read.
    /// </summary>
    public async Task<RuntimeReleases> LatestAsync(CancellationToken ct)
    {
        using JsonDocument unsloth = await GetAsync("unsloth/json", ct);
        string unslothVersion = Newest(ReleasesOf(unsloth), [])
            ?? throw Unreadable("unsloth");

        IReadOnlyList<(string Op, string Bound)> requirement = await ZooRequirementAsync(unslothVersion, ct);
        using JsonDocument zoo = await GetAsync($"{ZooName}/json", ct);
        string zooVersion = Newest(ReleasesOf(zoo), requirement) ?? throw Unreadable(ZooName);
        return new RuntimeReleases(unslothVersion, zooVersion);
    }

    // The unsloth_zoo requirement of one unsloth release, as its (operator, version) pairs. None when the release names no requirement.
    private async Task<IReadOnlyList<(string Op, string Bound)>> ZooRequirementAsync(string unslothVersion, CancellationToken ct)
    {
        using JsonDocument release = await GetAsync($"unsloth/{unslothVersion}/json", ct);
        if (!release.RootElement.TryGetProperty("info", out JsonElement info) || info.ValueKind != JsonValueKind.Object) throw Unreadable("unsloth");
        if (!info.TryGetProperty("requires_dist", out JsonElement requires) || requires.ValueKind != JsonValueKind.Array) return [];

        foreach (JsonElement entry in requires.EnumerateArray())
        {
            string text = entry.ValueKind == JsonValueKind.String ? entry.GetString() ?? string.Empty : string.Empty;
            string head = text.Split(';')[0].Trim();
            Match name = NameAtStart.Match(head);
            if (!name.Success || !string.Equals(name.Value.Replace('-', '_').Replace('.', '_'), ZooName, StringComparison.OrdinalIgnoreCase)) continue;
            return ParseConstraints(head[name.Length..].Trim().Trim('(', ')').Trim(), unslothVersion);
        }

        return [];
    }

    // "" or ">=2026.12.7,<2027.1" becomes its pairs. Any other form is refused, so no requirement is guessed.
    private static IReadOnlyList<(string Op, string Bound)> ParseConstraints(string spec, string unslothVersion)
    {
        var pairs = new List<(string Op, string Bound)>();
        if (spec.Length == 0) return pairs;
        foreach (string part in spec.Split(',').Select(part => part.Trim()))
        {
            Match match = Constraint.Match(part);
            if (!match.Success) throw new ModelLabException(ModelLabFailure.Upstream, $"The {ZooName} requirement of unsloth {unslothVersion} could not be read.");
            pairs.Add((match.Groups[1].Value, match.Groups[2].Value));
        }

        return pairs;
    }

    // The newest plain release that is offered (not all of its files yanked) and meets every constraint. Null when none does.
    private static string? Newest(JsonElement releases, IReadOnlyList<(string Op, string Bound)> constraints)
    {
        string? best = null;
        foreach (JsonProperty release in releases.EnumerateObject())
        {
            if (!ReleaseVersions.IsPlain(release.Name) || !Offered(release.Value)) continue;
            if (!constraints.All(constraint => ReleaseVersions.Satisfies(release.Name, constraint.Op, constraint.Bound))) continue;
            if (best is null || ReleaseVersions.Compare(release.Name, best) > 0) best = release.Name;
        }

        return best;
    }

    // True when the release has a file that is not yanked.
    private static bool Offered(JsonElement files) =>
        files.ValueKind == JsonValueKind.Array
        && files.EnumerateArray().Any(file => !(file.TryGetProperty("yanked", out JsonElement yanked) && yanked.ValueKind == JsonValueKind.True));

    private static JsonElement ReleasesOf(JsonDocument document) =>
        document.RootElement.TryGetProperty("releases", out JsonElement releases) && releases.ValueKind == JsonValueKind.Object
            ? releases
            : throw Unreadable("the package index");

    private async Task<JsonDocument> GetAsync(string path, CancellationToken ct)
    {
        string text;
        try
        {
            using HttpResponseMessage response = await _http.GetAsync(Root + path, ct);
            if (!response.IsSuccessStatusCode)
            {
                throw new ModelLabException(ModelLabFailure.Upstream, $"PyPI answered {(int)response.StatusCode} for {path}. Try again later.");
            }

            text = await response.Content.ReadAsStringAsync(ct);
        }
        catch (Exception exception) when (exception is HttpRequestException || (exception is TaskCanceledException && !ct.IsCancellationRequested))
        {
            throw new ModelLabException(ModelLabFailure.Upstream, "Could not reach PyPI to look for updates. Check the internet connection and try again.");
        }

        try
        {
            return JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            throw Unreadable(path);
        }
    }

    private static ModelLabException Unreadable(string what) =>
        new(ModelLabFailure.Upstream, $"The PyPI answer for {what} could not be read.");
}
