using System.Net;
using System.Net.Sockets;

namespace AgentFleet;

internal static partial class WebTools
{
    /// <summary>One address the checks approved, and whether a redirect from it may be followed.</summary>
    private readonly record struct PageRequest(Uri Url, IPAddress[] Addresses, bool MayRedirect);

    /// <summary>What one request produced: the page text, or the address a redirect points to.</summary>
    private readonly record struct PageOutcome(string? Text, Uri? Redirect);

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
        return await FollowRedirectsAsync(parsed, config, logger, timeout.Token, resolve, handlerFactory);
    }

    private static async Task<string> FollowRedirectsAsync(
        Uri start,
        FleetConfig config,
        ILogger logger,
        CancellationToken fetchToken,
        Func<string, CancellationToken, Task<IPAddress[]>> resolve,
        Func<Uri, IReadOnlyList<IPAddress>, HttpMessageHandler> handlerFactory)
    {
        IReadOnlySet<string>? fleetNodeAddresses = null;
        Uri current = start;
        for (int redirects = 0; ; redirects++)
        {
            if (!WebFetchPolicy.IsAllowedHost(current.IdnHost, config.WebFetchAllowedHosts))
            {
                return $"web_fetch only reads the hosts listed in tools.webFetch.allowedHosts; {current.IdnHost.Trim('[', ']')} is not on the list.";
            }

            fleetNodeAddresses ??= await WebFetchPolicy.FleetNodeAddressesAsync(config, resolve, fetchToken);
            (string? refusal, IPAddress[] addresses) = await CheckDestinationAsync(current, config, resolve, fleetNodeAddresses, logger, fetchToken);
            if (refusal is not null)
            {
                return refusal;
            }

            PageOutcome outcome = await RequestPageAsync(new PageRequest(current, addresses, redirects < MaxRedirects), handlerFactory, logger, fetchToken);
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

    private static string Refused(string host) =>
        $"web_fetch only reads public internet addresses; {host} is on this computer or the local network.";

    private static bool IsRedirect(HttpStatusCode statusCode) => statusCode is
        HttpStatusCode.MovedPermanently or HttpStatusCode.Redirect or HttpStatusCode.SeeOther or
        HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect or HttpStatusCode.MultipleChoices;
}
