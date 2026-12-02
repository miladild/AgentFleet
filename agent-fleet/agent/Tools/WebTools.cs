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
internal static partial class WebTools
{
    /// <summary>
    /// The name of the HTTP client that the search request takes from the client factory.
    /// </summary>
    public const string HttpClientName = "fleet-web";

    private const int DefaultMaxResults = 5;
    private const int HardMaxResults = 10;
    private const int MaxFetchCharacters = 12_000;
    private const int MaxFetchBytes = 2 * 1024 * 1024;
    private const int MaxRedirects = 5;
    private const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AgentFleet/1.0";
}
