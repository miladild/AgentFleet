using System.Text.Json;

namespace AgentFleet.Tests;

/// <summary>The web page reads the plan list alone to link chats to plans, so every row must name its conversation.</summary>
public sealed class PlanSummaryJsonTests
{
    [Theory]
    [InlineData("chat-1")]
    [InlineData(null)]
    public void A_row_always_carries_the_conversation_even_when_there_is_none(string? contextId)
    {
        var summary = new PlanSummary("id", "title", "done", 0, 1, DateTimeOffset.UnixEpoch, contextId);

        JsonElement json = JsonSerializer.SerializeToElement(summary, JsonSerializerOptions.Web);

        Assert.Equal(contextId, json.GetProperty("contextId").GetString());
    }
}
