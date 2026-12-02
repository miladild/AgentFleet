namespace AgentFleet.Tests;

public sealed partial class WebFetchAllowListTests
{
    [Theory]
    [InlineData("https://docs.example.com@other.example/page", "other.example", false)]
    [InlineData("https://other.example@docs.example.com/page", "docs.example.com", true)]
    [InlineData("https://docs.example.com:8443/page", "docs.example.com", true)]
    [InlineData("https://docs.example.com/page#https://other.example/", "docs.example.com", true)]
    public async Task Userinfo_port_and_fragment_do_not_change_the_checked_host(string url, string host, bool allowed)
    {
        var probe = new FetchProbe();
        string result = await probe.Fetch(url, Config(["docs.example.com"]));
        Assert.Equal(allowed ? "readable page" : Refusal(host), result);
        Assert.Equal(allowed ? 1 : 0, probe.Handlers);
    }

    [Fact]
    public async Task A_backslash_before_the_userinfo_is_not_read_as_a_host()
    {
        var probe = new FetchProbe();
        Assert.Equal("Error: url must be an absolute http(s) URL.",
            await probe.Fetch("https://docs.example.com\\@other.example/page", Config(["docs.example.com"])));
        Assert.Equal(0, probe.Handlers);
    }

    [Theory]
    [InlineData("[2001:db8:0:0:0:0:0:90]", true)]
    [InlineData("[2001:DB8::90]", true)]
    [InlineData("[::ffff:192.0.2.90]", true)]
    [InlineData("[2001:db8::91]", false)]
    public async Task Ipv6_spellings_match_the_listed_address(string host, bool allowed)
    {
        var probe = new FetchProbe();
        string result = await probe.Fetch($"https://{host}/page", Config(WebFetchPolicy.NormalizeAllowedHosts(["2001:db8::90", "192.0.2.90"])));
        Assert.Equal(allowed ? "readable page" : Refusal(host.Trim('[', ']')), result);
        Assert.Equal(allowed ? 1 : 0, probe.Handlers);
    }

    [Theory]
    [InlineData("https://3221226074/page")]
    [InlineData("https://0xC0.0.2.90/page")]
    public async Task Alternate_ipv4_spellings_match_the_listed_address(string url)
    {
        var probe = new FetchProbe();
        Assert.Equal("readable page", await probe.Fetch(url, Config(["192.0.2.90"])));
    }

    [Fact]
    public async Task An_ip_entry_does_not_match_a_name_that_resolves_to_it()
    {
        var probe = new FetchProbe();
        Assert.Equal(Refusal("alias.example.test"), await probe.Fetch("https://alias.example.test/page", Config(["192.0.2.90"])));
        Assert.Empty(probe.Resolved);
        Assert.Equal(0, probe.Handlers);
    }

    [Theory]
    [InlineData("/next", "docs.example.com", true)]
    [InlineData("https://DOCS.example.com./next", "docs.example.com", true)]
    [InlineData("http://docs.example.com/next", "docs.example.com", true)]
    [InlineData("//other.example/next", "other.example", false)]
    public async Task Redirect_locations_are_checked_by_the_host_they_resolve_to(string location, string host, bool allowed)
    {
        var probe = new FetchProbe { Redirect = location };
        string result = await probe.Fetch("https://docs.example.com/start", Config(["docs.example.com"]));
        Assert.Equal(allowed ? "readable page" : Refusal(host), result);
        Assert.Equal(allowed ? 2 : 1, probe.Requests.Count);
    }
}
