using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using HtmlAgilityPack;

namespace AgentFleet;

/// <summary>
/// Internet access for the fleet's models, running entirely on the hub - no new
/// machine, no container, no account or API key. Search goes through DuckDuckGo's
/// plain-HTML endpoint (html.duckduckgo.com/html/), the same lite, JS-free page
/// simple clients and CLI tools commonly use; no official API, no key, no per-query
/// cost. Fetch returns readable text (scripts/styles/nav stripped, HTML entities
/// decoded), not raw markup, since that's what these models can actually use.
/// Optional host restrictions apply to fetches through the fleet configuration.
/// </summary>
internal static class WebTools
{
    public const string HttpClientName = "fleet-web";

    private const int DefaultMaxResults = 5;
    private const int HardMaxResults = 10;
    private const int MaxFetchCharacters = 12_000;
    private const int MaxFetchBytes = 2 * 1024 * 1024;
    private const int MaxRedirects = 5;
    private const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AgentFleet/1.0";

    /// <summary>One address the checks approved, and whether a redirect from it may be followed.</summary>
    private readonly record struct PageRequest(Uri Url, IPAddress[] Addresses, bool MayRedirect);

    /// <summary>What one request produced: the page text, or the address a redirect points to.</summary>
    private readonly record struct PageOutcome(string? Text, Uri? Redirect);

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

    public static async Task<string> FetchUrlAsync(
        string url,
        FleetConfig config,
        ILogger logger,
        CancellationToken cancellationToken)
        => await FetchUrlAsync(
            url,
            config,
            logger,
            cancellationToken,
            WebFetchPolicy.ResolveAsync,
            WebFetchPolicy.CreateHandler);

    internal static async Task<string> FetchUrlAsync(
        string url,
        FleetConfig config,
        ILogger logger,
        CancellationToken cancellationToken,
        Func<string, CancellationToken, Task<IPAddress[]>> resolve,
        Func<Uri, IReadOnlyList<IPAddress>, HttpMessageHandler> handlerFactory)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? parsed) || parsed.Scheme is not ("http" or "https"))
        {
            return "Error: url must be an absolute http(s) URL.";
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        CancellationToken fetchToken = timeout.Token;
        IReadOnlySet<string>? fleetNodeAddresses = null;
        Uri current = parsed;
        for (int redirects = 0; ; redirects++)
        {
            if (!WebFetchPolicy.IsAllowedHost(current.IdnHost, config.WebFetchAllowedHosts))
            {
                return $"web_fetch only reads the hosts listed in tools.webFetch.allowedHosts; {current.IdnHost.Trim('[', ']')} is not on the list.";
            }

            fleetNodeAddresses ??= await WebFetchPolicy.FleetNodeAddressesAsync(config, resolve, fetchToken);
            (string? refusal, IPAddress[] addresses) = await CheckDestinationAsync(
                current,
                config,
                resolve,
                fleetNodeAddresses,
                logger,
                fetchToken);
            if (refusal is not null)
            {
                return refusal;
            }

            PageOutcome outcome = await RequestPageAsync(
                new PageRequest(current, addresses, redirects < MaxRedirects),
                handlerFactory,
                logger,
                fetchToken);
            if (outcome.Redirect is null)
            {
                return outcome.Text!;
            }

            current = outcome.Redirect;
        }
    }

    private static async Task<(string? Refusal, IPAddress[] Addresses)> CheckDestinationAsync(
        Uri current,
        FleetConfig config,
        Func<string, CancellationToken, Task<IPAddress[]>> resolve,
        IReadOnlySet<string> fleetNodeAddresses,
        ILogger logger,
        CancellationToken fetchToken)
    {
        if (WebFetchPolicy.Problem(current, config) is { } blockedHost)
        {
            return (Refused(blockedHost), Array.Empty<IPAddress>());
        }

        IPAddress[] addresses;
        try
        {
            addresses = await resolve(current.IdnHost, fetchToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or SocketException or ArgumentException or OperationCanceledException)
        {
            logger.LogWarning(exception, "web_fetch failed for url '{Url}'.", current);
            return ($"Error: could not reach {current}: {exception.Message}", Array.Empty<IPAddress>());
        }

        if (addresses.Length == 0 || addresses.Any(address => WebFetchPolicy.IsBlockedAddress(address, current, config, fleetNodeAddresses)))
        {
            return (Refused(current.Host.Trim('[', ']')), Array.Empty<IPAddress>());
        }

        return (null, addresses);
    }

    /// <summary>Sends the request to the approved address. A failure to reach it is reported as text, not thrown.</summary>
    private static async Task<PageOutcome> RequestPageAsync(
        PageRequest page,
        Func<Uri, IReadOnlyList<IPAddress>, HttpMessageHandler> handlerFactory,
        ILogger logger,
        CancellationToken fetchToken)
    {
        using var handler = handlerFactory(page.Url, page.Addresses);
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        using var request = new HttpRequestMessage(HttpMethod.Get, page.Url);
        request.Headers.UserAgent.ParseAdd(UserAgent);

        try
        {
            using HttpResponseMessage response = await client.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                fetchToken);

            if (IsRedirect(response.StatusCode) && response.Headers.Location is { } location && page.MayRedirect)
            {
                if (!Uri.TryCreate(page.Url, location, out Uri? next) || next.Scheme is not ("http" or "https"))
                {
                    return new PageOutcome("Error: redirect must be an absolute http(s) URL.", null);
                }

                return new PageOutcome(null, next);
            }

            return new PageOutcome(await ReadPageTextAsync(response, page.Url, fetchToken), null);
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException)
        {
            logger.LogWarning(exception, "web_fetch failed for url '{Url}'.", page.Url);
            return new PageOutcome($"Error: could not reach {page.Url}: {exception.Message}", null);
        }
    }

    private static async Task<string> ReadPageTextAsync(HttpResponseMessage response, Uri current, CancellationToken fetchToken)
    {
        if (!response.IsSuccessStatusCode)
        {
            return $"Error: {current} returned HTTP {(int)response.StatusCode}.";
        }

        string contentType = response.Content.Headers.ContentType?.MediaType ?? "";
        string body = await ReadBoundedBodyAsync(response.Content, fetchToken);

        if (!contentType.Contains("html", StringComparison.OrdinalIgnoreCase))
        {
            return Truncate(body, current.ToString());
        }

        return Truncate(HtmlToReadableText(body), current.ToString());
    }

    private static string HtmlToReadableText(string html)
    {
        HtmlDocument doc = ParseHtml(html);
        foreach (HtmlNode node in SelectNodes(doc, "//script|//style|//nav|//footer|//noscript|//header"))
        {
            node.Remove();
        }

        string text = WebUtility.HtmlDecode(doc.DocumentNode.InnerText);
        text = Regex.Replace(text, @"[ \t]+", " ");
        text = Regex.Replace(text, @"[ \t]*\n[ \t]*", "\n");
        return Regex.Replace(text, @"\n{3,}", "\n\n").Trim();
    }

    private static HtmlDocument ParseHtml(string html)
    {
        var doc = new HtmlDocument();
        doc.LoadHtml(html);
        return doc;
    }

    private static List<HtmlNode> SelectNodes(HtmlDocument doc, string xpath) =>
        (doc.DocumentNode.SelectNodes(xpath) ?? Enumerable.Empty<HtmlNode>()).ToList();

    private static string Refused(string host) =>
        $"web_fetch only reads public internet addresses; {host} is on this computer or the local network.";

    private static bool IsRedirect(HttpStatusCode statusCode) => statusCode is
        HttpStatusCode.MovedPermanently or HttpStatusCode.Redirect or HttpStatusCode.SeeOther or
        HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect or HttpStatusCode.MultipleChoices;

    private static async Task<string> ReadBoundedBodyAsync(HttpContent content, CancellationToken cancellationToken)
    {
        await using Stream input = await content.ReadAsStreamAsync(cancellationToken);
        using var output = new MemoryStream();
        byte[] buffer = new byte[8192];
        while (output.Length < MaxFetchBytes)
        {
            int count = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, MaxFetchBytes - output.Length)), cancellationToken);
            if (count == 0)
            {
                break;
            }

            await output.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
        }

        Encoding encoding = Encoding.UTF8;
        string? charset = content.Headers.ContentType?.CharSet?.Trim('"');
        if (!string.IsNullOrWhiteSpace(charset))
        {
            try
            {
                encoding = Encoding.GetEncoding(charset);
            }
            catch (ArgumentException)
            {
                // A bad charset label should not make an otherwise readable page unusable.
            }
        }

        return encoding.GetString(output.GetBuffer(), 0, (int)output.Length);
    }

    private static string Truncate(string text, string url)
    {
        if (text.Length <= MaxFetchCharacters)
        {
            return text;
        }

        return text[..MaxFetchCharacters] +
            $"\n\n[truncated: {url} returned {text.Length} characters, showing first {MaxFetchCharacters}]";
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
