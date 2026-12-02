using System.Net;

namespace AgentFleet.Tests;

public sealed partial class WebFetchTests
{
    [Fact]
    public async Task The_connection_uses_only_the_address_that_was_checked()
    {
        IPAddress checkedAddress = IPAddress.Parse("192.0.2.90");
        string? connectedAddress = null;
        await using Stream _ = await WebFetchPolicy.ConnectToCheckedAddressesAsync(
            new DnsEndPoint("public.example.test", 443),
            [checkedAddress],
            (address, _, _) =>
            {
                connectedAddress = address;
                return ValueTask.FromResult<Stream>(new MemoryStream());
            },
            CancellationToken.None);

        Assert.Equal(checkedAddress.ToString(), connectedAddress);
    }

    [Fact]
    public void The_fetch_handler_disables_proxy_and_automatic_redirects()
    {
        using SocketsHttpHandler handler = WebFetchPolicy.CreateHandler(
            new Uri("https://public.example.test/page"),
            [IPAddress.Parse("192.0.2.90")]);

        Assert.False(handler.UseProxy);
        Assert.False(handler.AllowAutoRedirect);
        Assert.NotNull(handler.ConnectCallback);
    }
}
