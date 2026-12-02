using System.Net;

namespace AgentFleet.Tests;

public sealed partial class WebFetchTests
{
    [Fact]
    public async Task The_body_reader_stops_at_two_megabytes_and_keeps_the_text_truncation()
    {
        var content = new CountingStream(3 * 1024 * 1024);
        var handler = new ReplyHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(content)
        });

        string result = await Fetch(
            "https://192.0.2.90/page",
            WebFetchPolicy.ResolveAsync,
            (_, _) => handler);

        Assert.Equal(2 * 1024 * 1024, content.BytesRead);
        Assert.Contains("[truncated:", result);
        Assert.StartsWith(new string('a', 12_000), result);
    }
}
