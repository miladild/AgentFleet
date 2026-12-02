using System.Net;
using System.Net.Sockets;

namespace AgentFleet.Tests;

public sealed partial class WebFetchTests
{
    [Fact]
    public async Task A_configured_fleet_node_host_is_always_refused()
    {
        bool handlerCalled = false;
        string result = await Fetch(
            "http://node.example.test/api/fleet-config",
            (_, _) => Task.FromResult(new[] { IPAddress.Parse("192.0.2.90") }),
            (_, _) =>
            {
                handlerCalled = true;
                return new ReplyHandler(_ => Ok());
            },
            ["node.example.test"],
            "http://node.example.test:11434/v1");

        Assert.Equal(Refusal("node.example.test"), result);
        Assert.False(handlerCalled);
    }

    [Fact]
    public async Task A_configured_fleet_node_address_is_refused_even_through_an_alias()
    {
        bool handlerCalled = false;
        string result = await Fetch(
            "http://node-alias.example.test/page",
            (_, _) => Task.FromResult(new[] { IPAddress.Parse("192.0.2.80") }),
            (_, _) =>
            {
                handlerCalled = true;
                return new ReplyHandler(_ => Ok());
            });

        Assert.Equal(Refusal("node-alias.example.test"), result);
        Assert.False(handlerCalled);
    }

    [Fact]
    public async Task An_allowed_name_that_resolves_to_a_fleet_node_named_by_host_is_refused()
    {
        bool handlerCalled = false;
        string result = await Fetch(
            "http://docs.example.test/guide",
            (_, _) => Task.FromResult(new[] { IPAddress.Parse("192.168.1.50") }),
            (_, _) =>
            {
                handlerCalled = true;
                return new ReplyHandler(_ => Ok());
            },
            ["docs.example.test"],
            "http://hub.example.test:11434/v1");

        Assert.Equal(Refusal("docs.example.test"), result);
        Assert.False(handlerCalled);
    }

    [Fact]
    public async Task A_public_name_that_resolves_to_a_fleet_node_named_by_host_is_refused()
    {
        bool handlerCalled = false;
        string result = await Fetch(
            "http://public.example.test/page",
            (_, _) => Task.FromResult(new[] { IPAddress.Parse("192.0.2.80") }),
            (_, _) =>
            {
                handlerCalled = true;
                return new ReplyHandler(_ => Ok());
            },
            nodeUrl: "http://hub.example.test:11434/v1");

        Assert.Equal(Refusal("public.example.test"), result);
        Assert.False(handlerCalled);
    }

    [Fact]
    public async Task An_unresolvable_fleet_node_name_does_not_stop_an_ordinary_public_fetch()
    {
        var resolvedHosts = new List<string>();
        var handler = new ReplyHandler(_ => Ok());
        string result = await Fetch(
            "https://public.example.test/page",
            (host, _) =>
            {
                resolvedHosts.Add(host);
                if (host == "hub.example.test")
                {
                    throw new SocketException((int)SocketError.HostNotFound);
                }

                return Task.FromResult(new[] { IPAddress.Parse("192.0.2.90") });
            },
            (_, _) => handler,
            nodeUrl: "http://hub.example.test:11434/v1");

        Assert.Equal("readable page", result);
        Assert.Contains("hub.example.test", resolvedHosts);
        Assert.Equal("https://public.example.test/page", Assert.Single(handler.Requests)?.ToString());
    }
}
