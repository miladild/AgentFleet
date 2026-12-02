namespace AgentFleet.Tests;

public sealed partial class WebFetchTests
{
    [Theory]
    [InlineData("[::7f00:1]")]
    [InlineData("[::127.0.0.1]")]
    [InlineData("[2002:7f00:1::]")]
    [InlineData("[2002:0a00:0009::]")]
    [InlineData("[64:ff9b::7f00:1]")]
    public async Task An_ipv6_form_that_embeds_an_internal_ipv4_address_is_refused_before_the_handler(string host)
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

    [Fact]
    public async Task A_6to4_form_of_a_documentation_ipv4_address_is_not_refused_by_the_embedded_rule()
    {
        var handler = new ReplyHandler(_ => Ok());
        string result = await Fetch(
            "http://[2002:c000:0204::]/page",
            WebFetchPolicy.ResolveAsync,
            (_, _) => handler);

        Assert.Equal("readable page", result);
        Assert.Single(handler.Requests);
    }
}
