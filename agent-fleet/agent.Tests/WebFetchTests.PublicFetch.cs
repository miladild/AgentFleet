using System.Net;

namespace AgentFleet.Tests;

public sealed partial class WebFetchTests
{
    [Fact]
    public async Task A_public_literal_is_allowed_without_real_network_access()
    {
        var handler = new ReplyHandler(_ => Ok());
        IReadOnlyList<IPAddress>? connectedAddresses = null;

        string result = await Fetch(
            "https://192.0.2.90/page",
            WebFetchPolicy.ResolveAsync,
            (_, addresses) =>
            {
                connectedAddresses = addresses;
                return handler;
            });

        Assert.Equal("readable page", result);
        Assert.Equal("https://192.0.2.90/page", Assert.Single(handler.Requests)?.ToString());
        Assert.Equal(IPAddress.Parse("192.0.2.90"), Assert.Single(connectedAddresses!));
    }

    [Fact]
    public async Task A_public_name_with_any_private_dns_answer_is_refused()
    {
        int resolverCalls = 0;
        bool handlerCalled = false;

        string result = await Fetch(
            "https://public.example.test/page",
            (_, _) =>
            {
                resolverCalls++;
                return Task.FromResult(new[] { IPAddress.Parse("192.0.2.90"), IPAddress.Parse("10.0.0.9") });
            },
            (_, _) =>
            {
                handlerCalled = true;
                return new ReplyHandler(_ => Ok());
            });

        Assert.Equal(Refusal("public.example.test"), result);
        Assert.Equal(1, resolverCalls);
        Assert.False(handlerCalled);
    }
}
