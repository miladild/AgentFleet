namespace AgentFleet;

/// <summary>
/// The one question a health probe asks a machine, sent in the form that machine's API takes.
/// </summary>
internal sealed partial class FleetHealthMonitor
{
    // Magnitude thinks unless told not to, and 32 tokens of thinking would end with no answer: it is told to answer directly.
    private static HttpRequestMessage OpenAiProbeRequest(FleetNodeDefinition node) =>
        NodeApi.WithMagnitudeKey(new(HttpMethod.Post, new Uri(node.OpenAiEndpoint.ToString().TrimEnd('/') + "/chat/completions"))
        {
            Content = node.IsMagnitude
                ? JsonContent.Create(new
                {
                    model = node.Model,
                    messages = new[] { new { role = "user", content = "Reply only OK." } },
                    max_tokens = 32,
                    stream = false,
                    reasoning_effort = NodeApi.MagnitudeReasoningOff
                })
                : JsonContent.Create(new
                {
                    model = node.Model,
                    messages = new[] { new { role = "user", content = "Reply only OK." } },
                    max_tokens = 32,
                    stream = false
                })
        }, node.Api);

    private static HttpRequestMessage NativeProbeRequest(FleetNodeDefinition node, int window) =>
        new(HttpMethod.Post, new Uri(node.OllamaRoot, "api/chat"))
        {
            Content = JsonContent.Create(new
            {
                model = node.Model,
                messages = new[] { new { role = "user", content = "Reply only OK." } },
                stream = false,
                think = false,
                options = new { num_ctx = window, num_predict = 16 }
            })
        };
}
