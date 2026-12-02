using System.Net;
using HtmlAgilityPack;

namespace AgentFleet;

/// <summary>
/// The web_search tool: queries the search engine's HTML results page and turns its entries into numbered title, link and snippet text.
/// </summary>
internal static partial class WebTools
{
    /// <summary>
    /// Searches the web and returns up to the requested number of results, or the default when none is given, capped at the hard limit.
    /// </summary>
    public static async Task<string> SearchWebAsync(
        string query,
        int? maxResults,
        IHttpClientFactory httpClientFactory,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return "Error: query must not be empty.";
        }

        int limit = Math.Clamp(maxResults is > 0 ? maxResults.Value : DefaultMaxResults, 1, HardMaxResults);

        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"https://html.duckduckgo.com/html/?q={Uri.EscapeDataString(query)}");
        request.Headers.UserAgent.ParseAdd(UserAgent);

        HttpResponseMessage response;
        try
        {
            HttpClient client = httpClientFactory.CreateClient(HttpClientName);
            response = await client.SendAsync(request, cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(exception, "web_search failed for query '{Query}'.", query);
            return $"Error: could not reach the search engine: {exception.Message}";
        }

        return await ReadSearchResponseAsync(response, query, limit, cancellationToken);
    }

    // Disposes the response. An HTTP error is reported as the text the tool returns; otherwise the page is parsed into results.
    private static async Task<string> ReadSearchResponseAsync(HttpResponseMessage response, string query, int limit, CancellationToken cancellationToken)
    {
        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                return $"Error: search engine returned HTTP {(int)response.StatusCode}.";
            }

            List<string> results = ParseSearchResults(await response.Content.ReadAsStringAsync(cancellationToken), limit);
            return results.Count == 0 ? $"No results found for \"{query}\"." : string.Join("\n\n", results);
        }
    }

    /// <summary>Numbered entries with title, link and snippet, in page order. Entries without a title or link are skipped.</summary>
    private static List<string> ParseSearchResults(string html, int limit)
    {
        HtmlDocument doc = ParseHtml(html);
        List<HtmlNode> titleNodes = SelectNodes(doc, "//a[contains(concat(' ', normalize-space(@class), ' '), ' result__a ')]");
        List<HtmlNode> snippetNodes = SelectNodes(doc, "//*[contains(concat(' ', normalize-space(@class), ' '), ' result__snippet ')]");

        var results = new List<string>();
        for (int i = 0; i < titleNodes.Count && results.Count < limit; i++)
        {
            string title = WebUtility.HtmlDecode(titleNodes[i].InnerText).Trim();
            string url = ResolveDuckDuckGoUrl(titleNodes[i].GetAttributeValue("href", ""));
            if (title.Length == 0 || url.Length == 0)
            {
                continue;
            }

            string snippet = i < snippetNodes.Count ? WebUtility.HtmlDecode(snippetNodes[i].InnerText).Trim() : "";
            results.Add($"{results.Count + 1}. {title}\n   {url}\n   {snippet}");
        }

        return results;
    }

    // DuckDuckGo's HTML results wrap each link in a redirect:
    // //duckduckgo.com/l/?uddg=<url-encoded-real-url>&rut=...
    private static string ResolveDuckDuckGoUrl(string href)
    {
        if (string.IsNullOrWhiteSpace(href))
        {
            return "";
        }

        int uddgIndex = href.IndexOf("uddg=", StringComparison.Ordinal);
        if (uddgIndex < 0)
        {
            return href.StartsWith("//", StringComparison.Ordinal) ? "https:" + href : href;
        }

        string encoded = href[(uddgIndex + 5)..];
        int ampersand = encoded.IndexOf('&');
        if (ampersand >= 0)
        {
            encoded = encoded[..ampersand];
        }

        return Uri.UnescapeDataString(encoded);
    }
}
