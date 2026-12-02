using System.Net;

namespace AgentFleet.Tests;

public sealed partial class WebFetchTests
{
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("10.2.3.4")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.254")]
    [InlineData("192.168.4.5")]
    [InlineData("169.254.1.2")]
    [InlineData("100.64.1.2")]
    [InlineData("100.127.255.254")]
    [InlineData("0.0.0.0")]
    [InlineData("0.1.2.3")]
    [InlineData("224.0.0.1")]
    [InlineData("255.255.255.255")]
    [InlineData("[::]")]
    [InlineData("[::1]")]
    [InlineData("[fe80::1]")]
    [InlineData("[fd12::1]")]
    [InlineData("[ff02::1]")]
    [InlineData("[::ffff:127.0.0.1]")]
    public async Task An_internal_or_non_routable_literal_is_refused_before_the_handler(string host)
    {
        bool handlerCalled = false;
        string result = await Fetch(
            $"http://{host}/page",
            WebFetchPolicy.ResolveAsync,
            (_, _) =>
            {
                handlerCalled = true;
                return new ReplyHandler(_ => Ok());
            });

        Assert.Equal(Refusal(new Uri($"http://{host}/page").Host.Trim('[', ']')), result);
        Assert.False(handlerCalled);
    }

    [Theory]
    [InlineData("http://printer/page")]
    [InlineData("http://docs.local/page")]
    [InlineData("http://docs.lan/page")]
    [InlineData("http://docs.internal/page")]
    [InlineData("http://docs.localhost/page")]
    public async Task A_local_name_is_refused_without_resolving_it(string url)
    {
        bool resolved = false;
        bool handlerCalled = false;
        Uri uri = new(url);

        string result = await Fetch(
            url,
            (host, _) =>
            {
                resolved = true;
                return Task.FromResult(new[] { IPAddress.Parse("192.0.2.90") });
            },
            (_, _) =>
            {
                handlerCalled = true;
                return new ReplyHandler(_ => Ok());
            });

        Assert.Equal(Refusal(uri.Host), result);
        Assert.False(resolved);
        Assert.False(handlerCalled);
    }
}
