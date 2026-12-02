using System.Net;

namespace AgentFleet.Tests;

public sealed partial class WebFetchTests
{
    [Fact]
    public async Task A_redirect_to_loopback_is_refused_at_the_redirect_hop()
    {
        int resolverCalls = 0;
        var firstHandler = new ReplyHandler(_ => new HttpResponseMessage(HttpStatusCode.Redirect)
        {
            Headers = { Location = new Uri("http://127.0.0.1/private") }
        });
        int handlersCreated = 0;

        string result = await Fetch(
            "https://public.example.test/start",
            (host, _) =>
            {
                resolverCalls++;
                return Task.FromResult(new[]
                {
                    IPAddress.TryParse(host.Trim('[', ']'), out IPAddress? literal)
                        ? literal
                        : IPAddress.Parse("192.0.2.90")
                });
            },
            (_, _) =>
            {
                handlersCreated++;
                return firstHandler;
            });

        Assert.Equal(Refusal("127.0.0.1"), result);
        Assert.Equal(2, resolverCalls);
        Assert.Equal(1, handlersCreated);
        Assert.Single(firstHandler.Requests);
    }
}
