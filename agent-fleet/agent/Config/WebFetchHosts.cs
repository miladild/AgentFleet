using System.Globalization;
using System.Net;

namespace AgentFleet;

/// <summary>
/// The host names and addresses in the web-fetch allow lists, checked and written in one canonical form. They live in
/// Config so that reading the settings does not depend on the tools.
/// </summary>
internal static class WebFetchHosts
{
    /// <summary>
    /// Checks the internal host names of a web-fetch allow list and returns them sorted and in canonical form. An entry that
    /// is neither a host name nor an address is refused.
    /// </summary>
    public static IReadOnlyList<string> NormalizeAllowedInternalHosts(IReadOnlyList<string>? hosts)
    {
        if (hosts is null)
        {
            return [];
        }

        var normalized = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string? entry in hosts)
        {
            string host = CanonicalHost(entry ?? "");
            if (host.Length == 0 || (IPAddress.TryParse(host, out _) == false && Uri.CheckHostName(host) != UriHostNameType.Dns))
            {
                throw new InvalidOperationException(
                    "tools.webFetch.allowedInternalHosts entries must be exact host names or IP addresses.");
            }

            normalized.Add(host);
        }

        return normalized.Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>
    /// Checks the entries of a web-fetch allow list and returns them sorted and in canonical form. A leading *. marks a
    /// domain with all its sub-domains; an entry that is not a host name, an address or such a domain is refused.
    /// </summary>
    public static IReadOnlyList<string> NormalizeAllowedHosts(IReadOnlyList<string>? hosts)
    {
        var normalized = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string? entry in hosts ?? [])
        {
            string value = (entry ?? "").Trim();
            bool wildcard = value.StartsWith("*.", StringComparison.Ordinal);
            string candidate = wildcard ? value[2..] : value;
            bool address = IPAddress.TryParse(candidate, out _);
            // Names are compared in the punycode form that URLs carry, so a Unicode entry matches its URL.
            string? ascii = address ? candidate : PunycodeName(candidate);
            string host = ascii is null ? "" : CanonicalHost(ascii);
            if (host.Length == 0 || value.Any(char.IsWhiteSpace) ||
                (wildcard && address) || (!address && (ascii is null || !IsHostName(ascii))))
            {
                throw new InvalidOperationException(
                    "tools.webFetch.allowedHosts entries must be exact host names, IP addresses or *. followed by a host name.");
            }

            normalized.Add(wildcard ? "*." + host : host);
        }

        return normalized.Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static bool IsHostName(string name) => Uri.CheckHostName(name.TrimEnd('.')) == UriHostNameType.Dns;

    private static string? PunycodeName(string name)
    {
        if (name.All(char.IsAscii))
        {
            return name;
        }

        try
        {
            return new IdnMapping().GetAscii(name);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// Writes a host name or address in the one form the allow-list comparisons use: trimmed, without brackets or a final
    /// dot, lower case, and an IPv4-mapped IPv6 address as plain IPv4.
    /// </summary>
    internal static string CanonicalHost(string host)
    {
        string trimmed = host.Trim().Trim('[', ']').TrimEnd('.');
        return IPAddress.TryParse(trimmed, out IPAddress? address)
            ? (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString()
            : trimmed.ToLowerInvariant();
    }
}
