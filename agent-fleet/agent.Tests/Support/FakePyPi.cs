using System.Net;
using System.Text;

namespace AgentFleet.Tests;

/// <summary>Stands in for the PyPI JSON API: answers the pages it is given, 404 for any other, and fails every request when offline.</summary>
internal sealed class FakePyPi : HttpMessageHandler
{
    /// <summary>The JSON text of each page by its path after /pypi/, such as "unsloth/json".</summary>
    public Dictionary<string, string> Pages { get; } = new(StringComparer.Ordinal);

    /// <summary>The paths requested, in order.</summary>
    public List<string> Requests { get; } = [];

    /// <summary>True makes every request fail as a lost connection does.</summary>
    public bool Offline { get; set; }

    /// <summary>A releases page: each release with whether its files are yanked.</summary>
    public static string Releases(params (string Version, bool Yanked)[] releases)
    {
        var entries = releases.Select(release => $"\"{release.Version}\": [{{\"yanked\": {(release.Yanked ? "true" : "false")}}}]");
        return $"{{\"info\": {{}}, \"releases\": {{{string.Join(", ", entries)}}}}}";
    }

    /// <summary>A release page for one unsloth version, with its requirements.</summary>
    public static string Requirements(params string[] requiresDist)
    {
        string list = string.Join(", ", requiresDist.Select(text => $"\"{text}\""));
        return $"{{\"info\": {{\"requires_dist\": [{list}]}}}}";
    }

    /// <inheritdoc />
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string path = request.RequestUri!.AbsolutePath.Replace("/pypi/", string.Empty, StringComparison.Ordinal);
        lock (Requests)
        {
            Requests.Add(path);
        }

        if (Offline)
        {
            throw new HttpRequestException("The network is down.");
        }

        if (!Pages.TryGetValue(path, out string? page))
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(page, Encoding.UTF8, "application/json") });
    }
}
