using System.Net;

namespace AgentFleet.Tests;

public sealed partial class WebFetchTests
{
    [Fact]
    public async Task An_explicit_internal_host_can_be_fetched()
    {
        var handler = new ReplyHandler(_ => Ok());
        IReadOnlyList<IPAddress>? connectedAddresses = null;

        string result = await Fetch(
            "http://docs.example.test/guide",
            (_, _) => Task.FromResult(new[] { IPAddress.Parse("192.168.1.50") }),
            (_, addresses) =>
            {
                connectedAddresses = addresses;
                return handler;
            },
            ["docs.example.test"]);

        Assert.Equal("readable page", result);
        Assert.Single(handler.Requests);
        Assert.Equal(IPAddress.Parse("192.168.1.50"), Assert.Single(connectedAddresses!));
    }

    [Fact]
    public async Task An_explicit_internal_address_can_be_fetched_through_a_name()
    {
        var handler = new ReplyHandler(_ => Ok());
        string result = await Fetch(
            "http://docs.example.test/guide",
            (_, _) => Task.FromResult(new[] { IPAddress.Parse("192.168.1.50") }),
            (_, _) => handler,
            ["192.168.1.50"]);

        Assert.Equal("readable page", result);
        Assert.Single(handler.Requests);
    }
}
