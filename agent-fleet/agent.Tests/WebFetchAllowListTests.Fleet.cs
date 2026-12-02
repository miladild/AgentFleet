namespace AgentFleet.Tests;

public sealed partial class WebFetchAllowListTests
{
    [Theory]
    [InlineData("node.example.test", "http://node.example.test/page", "http://node.example.test/v1")]
    [InlineData("192.0.2.80", "http://192.0.2.80/page", "http://192.0.2.80/v1")]
    public async Task A_fleet_node_on_the_list_is_still_refused(string node, string url, string nodeUrl)
    {
        var probe = new FetchProbe();
        Assert.Equal($"web_fetch only reads public internet addresses; {node} is on this computer or the local network.",
            await probe.Fetch(url, Config(WebFetchPolicy.NormalizeAllowedHosts([node]), nodeUrl: nodeUrl)));
        Assert.Equal(0, probe.Handlers);
    }

    [Theory]
    [InlineData("bücher.example.test", "https://xn--bcher-kva.example.test/page")]
    [InlineData("xn--bcher-kva.example.test", "https://bücher.example.test/page")]
    public async Task Idn_entries_and_urls_match_in_their_punycode_form(string entry, string url)
    {
        var probe = new FetchProbe();
        Assert.Equal("readable page", await probe.Fetch(url, Config(WebFetchPolicy.NormalizeAllowedHosts([entry]))));
        Assert.Equal(1, probe.Handlers);
    }

    [Fact]
    public void Idn_entries_are_stored_in_their_punycode_form()
    {
        Assert.Equal(["xn--bcher-kva.example.test"], WebFetchPolicy.NormalizeAllowedHosts(["Bücher.example.test"]));
        Assert.Equal(["*.xn--bcher-kva.example.test"], WebFetchPolicy.NormalizeAllowedHosts(["*.Bücher.example.test"]));
    }

    [Fact]
    public void Ip_entries_written_two_ways_are_one_entry()
    {
        Assert.Equal(["2001:db8::90"], WebFetchPolicy.NormalizeAllowedHosts(["2001:db8:0::90", "[2001:DB8::90]"]));
        Assert.Equal(["192.0.2.90"], WebFetchPolicy.NormalizeAllowedHosts(["::ffff:192.0.2.90", "192.0.2.90"]));
        Assert.Equal(["192.0.2.90"], WebFetchPolicy.NormalizeAllowedHosts(["3221226074", "0xC0.0.2.90"]));
        Assert.Equal(["docs.example.com"], WebFetchPolicy.NormalizeAllowedHosts(["docs.exa​mple.com"]));
    }
}
