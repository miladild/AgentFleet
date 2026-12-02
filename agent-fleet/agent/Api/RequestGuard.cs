using System.Net;

namespace AgentFleet;

/// <summary>
/// Protects a service that has no login from being driven by a web page. A page you visit in a
/// browser can make your browser send requests to this backend on this machine, and with
/// DNS rebinding a hostile site can even make those requests look same-origin. Both are stopped
/// by insisting that the address the request was sent to is one this machine is meant to answer to.
///
/// Allowed: localhost, any IP address written out as digits (an attacker cannot rebind those),
/// this machine's own name, and names listed in FLEET_ALLOWED_HOSTS. A request carrying an Origin
/// header (which only browsers add) is held to a narrower rule, because the Origin names the page that
/// sent it and anyone can serve a page from an IP address: it must be this computer, the very address
/// the request was sent to, this machine's name, or a listed name.
/// </summary>
internal static class RequestGuard
{
    /// <summary>Splits the allowed-hosts setting into names, separated by commas, semicolons or spaces.</summary>
    public static IReadOnlyList<string> ParseAllowedNames(string? setting) =>
        (setting ?? string.Empty)
            .Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();

    /// <summary>Says whether a Host header names this computer, an IP address, or one of the listed names.</summary>
    public static bool IsAllowedHost(string? hostHeader, IReadOnlyCollection<string> extraNames)
    {
        if (string.IsNullOrWhiteSpace(hostHeader))
        {
            return false;
        }

        string host = HostOnly(hostHeader.Trim());
        if (host.Length == 0)
        {
            return false;
        }

        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (IPAddress.TryParse(host, out _))
        {
            return true;
        }

        return IsMachineName(host) || extraNames.Contains(host, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Says whether an Origin header comes from a page that may use this backend, under the narrower rule for browser requests.</summary>
    public static bool IsAllowedOrigin(string? origin, string? hostHeader, IReadOnlyCollection<string> extraNames)
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("http" or "https"))
        {
            return false;
        }

        string page = HostOnly(uri.Host);
        if (page.Length == 0)
        {
            return false;
        }

        if (IsThisComputer(page) || IsMachineName(page) || extraNames.Contains(page, StringComparer.OrdinalIgnoreCase))
        {
            return true;
        }

        return !string.IsNullOrWhiteSpace(hostHeader) && IsSameHost(page, HostOnly(hostHeader.Trim()));
    }

    // localhost and the loopback addresses. A name such as "127.example.com" is not one of them.
    private static bool IsThisComputer(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) ||
        (IPAddress.TryParse(host, out IPAddress? address) && IPAddress.IsLoopback(address));

    private static bool IsMachineName(string host) =>
        host.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase) ||
        host.Equals(Environment.MachineName + ".local", StringComparison.OrdinalIgnoreCase);

    // Two spellings of one IP address are the same host.
    private static bool IsSameHost(string first, string second) =>
        first.Equals(second, StringComparison.OrdinalIgnoreCase) ||
        (IPAddress.TryParse(first, out IPAddress? a) && IPAddress.TryParse(second, out IPAddress? b) && a.Equals(b));

    // "host", "host:8000", "[::1]" and "[::1]:8000" all reduce to the host alone.
    private static string HostOnly(string hostHeader)
    {
        if (hostHeader.StartsWith('['))
        {
            int end = hostHeader.IndexOf(']');
            return end > 0 ? hostHeader[1..end] : string.Empty;
        }

        int colon = hostHeader.LastIndexOf(':');
        return colon >= 0 ? hostHeader[..colon] : hostHeader;
    }

    /// <summary>Puts the host and origin check in front of the whole app: a request that fails it gets 403 and never reaches a route.</summary>
    public static void Use(IApplicationBuilder app, IReadOnlyCollection<string> extraNames)
    {
        app.Use(async (context, next) =>
        {
            bool hostOk = IsAllowedHost(context.Request.Host.Value, extraNames);
            bool originOk = !context.Request.Headers.TryGetValue("Origin", out var origin) ||
                            IsAllowedOrigin(origin.ToString(), context.Request.Host.Value, extraNames);
            if (hostOk && originOk)
            {
                await next();
                return;
            }

            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsync(
                "Refused: the fleet only answers requests addressed to localhost, an IP address, or this machine's own name. " +
                "If you reach it by another name, list that name in FLEET_ALLOWED_HOSTS.");
        });
    }
}
