namespace AgentFleet.Tests;

public sealed partial class WebFetchAllowListTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_missing_or_empty_list_keeps_public_fetches(bool empty)
    {
        var probe = new FetchProbe();
        Assert.Equal("readable page", await probe.Fetch("https://public.example.test/page", Config(empty ? [] : null)));
        Assert.Single(probe.Resolved);
        Assert.Single(probe.Requests);
    }

    [Theory]
    [InlineData("docs.example.com", true)]
    [InlineData("other.example.com", false)]
    [InlineData("Docs.Example.COM.", true)]
    public async Task Exact_hosts_ignore_case_and_a_trailing_dot(string host, bool allowed)
    {
        var probe = new FetchProbe();
        string result = await probe.Fetch($"https://{host}/page", Config(["docs.example.com"]));
        Assert.Equal(allowed ? "readable page" : Refusal(new Uri($"https://{host}/page").IdnHost), result);
        Assert.Equal(allowed ? 1 : 0, probe.Resolved.Count);
        Assert.Equal(allowed ? 1 : 0, probe.Handlers);
    }

    [Theory]
    [InlineData("a.example.com", true)]
    [InlineData("a.b.example.com", true)]
    [InlineData("example.com", false)]
    [InlineData("badexample.com", false)]
    [InlineData("example.com.attacker.example", false)]
    public async Task Wildcards_match_only_subdomains(string host, bool allowed)
    {
        var probe = new FetchProbe();
        string result = await probe.Fetch($"https://{host}/page", Config(["*.example.com"]));
        Assert.Equal(allowed ? "readable page" : Refusal(host), result);
        Assert.Equal(allowed ? 1 : 0, probe.Resolved.Count);
        Assert.Equal(allowed ? 1 : 0, probe.Handlers);
    }

    [Fact]
    public async Task A_refused_host_does_not_even_resolve_fleet_nodes()
    {
        var probe = new FetchProbe();
        Assert.Equal(Refusal("other.example.test"), await probe.Fetch("https://other.example.test/page",
            Config(["docs.example.test"], nodeUrl: "http://node.example.test/v1")));
        Assert.Empty(probe.Resolved);
        Assert.Equal(0, probe.Handlers);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Each_redirect_checks_the_next_host_before_resolving(bool allowed)
    {
        var probe = new FetchProbe { Redirect = "https://next.example.test/page" };
        string result = await probe.Fetch("https://docs.example.test/start",
            Config(allowed ? ["docs.example.test", "next.example.test"] : ["docs.example.test"]));
        Assert.Equal(allowed ? "readable page" : Refusal("next.example.test"), result);
        Assert.Equal(allowed ? 2 : 1, probe.Resolved.Count);
        Assert.Equal(allowed ? 2 : 1, probe.Handlers);
        Assert.Equal(allowed ? 2 : 1, probe.Requests.Count);
    }

    [Theory]
    [InlineData("192.0.2.90", true)]
    [InlineData("192.0.2.91", false)]
    [InlineData("[2001:db8::90]", true)]
    [InlineData("[2001:db8::91]", false)]
    public async Task Ip_literals_match_only_the_listed_address(string host, bool allowed)
    {
        var probe = new FetchProbe();
        string result = await probe.Fetch($"https://{host}/page", Config(["192.0.2.90", "2001:db8::90"]));
        Assert.Equal(allowed ? "readable page" : Refusal(host.Trim('[', ']')), result);
        Assert.Equal(allowed ? 1 : 0, probe.Resolved.Count);
        Assert.Equal(allowed ? 1 : 0, probe.Handlers);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Internal_exceptions_must_also_match_the_host_list(bool restricted)
    {
        var probe = new FetchProbe { Address = "127.0.0.1" };
        string result = await probe.Fetch("http://docs.example.test/page",
            Config(restricted ? ["other.example.test"] : [], ["docs.example.test"]));
        Assert.Equal(restricted ? Refusal("docs.example.test") : "readable page", result);
        Assert.Equal(restricted ? 0 : 1, probe.Resolved.Count);
        Assert.Equal(restricted ? 0 : 1, probe.Handlers);
    }

    [Fact]
    public async Task An_internal_host_matching_both_lists_can_still_be_fetched()
    {
        var probe = new FetchProbe { Address = "127.0.0.1" };
        Assert.Equal("readable page", await probe.Fetch("http://docs.example.test/page",
            Config(["docs.example.test"], ["docs.example.test"])));
        Assert.Single(probe.Resolved);
        Assert.Equal(1, probe.Handlers);
    }

    [Fact]
    public async Task Matching_both_lists_does_not_bypass_the_fleet_node_guard()
    {
        var probe = new FetchProbe();
        string result = await probe.Fetch("http://node.example.test/page",
            Config(["node.example.test"], ["node.example.test"], "http://node.example.test/v1"));
        Assert.Equal("web_fetch only reads public internet addresses; node.example.test is on this computer or the local network.", result);
        Assert.Equal(0, probe.Handlers);
    }

    [Fact]
    public async Task A_listed_public_name_still_cannot_resolve_to_a_private_address()
    {
        var probe = new FetchProbe { Address = "127.0.0.1" };
        Assert.StartsWith("web_fetch only reads public internet addresses;",
            await probe.Fetch("https://docs.example.test/page", Config(["docs.example.test"])));
        Assert.Equal(0, probe.Handlers);
    }
}
