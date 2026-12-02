using System.Net;

namespace AgentFleet;

/// <summary>The rules for the address that plan notices are posted to. The name itself is checked when a notice is sent.</summary>
internal static class NoticeAddress
{
    /// <summary>Why a URL cannot be a notice address, or null when it can (the name is resolved later, when a notice is sent).</summary>
    public static string? Problem(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("http" or "https"))
        {
            return "notifyUrl must be an http or https address.";
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            return "notifyUrl must not carry a user name or password.";
        }

        if (IPAddress.TryParse(uri.Host.Trim('[', ']'), out IPAddress? literal) && !IpAddressPolicy.IsPrivate(literal))
        {
            return "notifyUrl must be on the private network (the fleet is LAN-only).";
        }

        return null;
    }
}
