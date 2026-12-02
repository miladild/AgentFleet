namespace AgentFleet.Tests;

public sealed partial class WebFetchAllowListTests
{
    [Fact]
    public void Entries_are_trimmed_canonicalized_deduplicated_and_sorted()
    {
        Assert.Equal(["*.example.com", "192.0.2.90", "2001:db8::90", "docs.example.com"],
            WebFetchPolicy.NormalizeAllowedHosts([" Docs.Example.COM. ", "*.Example.COM.", "docs.example.com", "192.0.2.90", "[2001:db8::90]"]));
        Assert.Empty(WebFetchPolicy.NormalizeAllowedHosts(null));
        Assert.Empty(WebFetchPolicy.NormalizeAllowedHosts([]));
    }

    [Theory]
    [InlineData("https://docs.example.com")]
    [InlineData("docs.example.com/path")]
    [InlineData("docs.example.com:443")]
    [InlineData("docs example.com")]
    [InlineData("*")]
    [InlineData("*.")]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(null)]
    [InlineData("*.192.0.2.90")]
    [InlineData("foo.*.example.com")]
    [InlineData("[docs.example.com]")]
    [InlineData("docs.example.com?query=value")]
    [InlineData("docs.example.com#fragment")]
    [InlineData("docs\u0000.example.com")]
    [InlineData("docs.example.com\u0007")]
    [InlineData("doc\ts.example.com")]
    [InlineData("example..com")]
    [InlineData(".example.com")]
    public void Invalid_entries_are_rejected(string? entry)
    {
        var error = Assert.Throws<InvalidOperationException>(() => WebFetchPolicy.NormalizeAllowedHosts([entry!]));
        Assert.Contains("tools.webFetch.allowedHosts", error.Message);
    }
}
