namespace AgentFleet;

/// <summary>
/// The one question a health probe asks a machine, sent in the form that machine's API takes.
/// </summary>
internal sealed partial class FleetHealthMonitor
{
    // Magnitude thinks unless told not to, and 32 tokens of thinking would end with no answer: it is told to answer directly. Junie
    // Local is told the same, so a change of its own setting cannot make the probe fail. The question names the model by the id the
    // server lists it under (modelId), as every other request to such a server does: with nothing loaded, Magnitude loads only by its
    // own id and Junie Local only by the exact spelling of its own. Strata is also told through its prompt template's switch.
    private static HttpRequestMessage OpenAiProbeRequest(FleetNodeDefinition node, string? modelId) =>
        NodeApi.WithKey(new(HttpMethod.Post, new Uri(node.OpenAiEndpoint.ToString().TrimEnd('/') + "/chat/completions"))
        {
            Content = node.HoldsOneModel
                ? JsonContent.Create(EngineQuestion(modelId ?? node.Model, templateSwitch: node.IsStrata))
                : JsonContent.Create(new
                {
                    model = node.Model,
                    messages = new[] { new { role = "user", content = "Reply only OK." } },
                    max_tokens = 32,
                    stream = false
                })
        }, node.Api);

    private static Dictionary<string, object> EngineQuestion(string model, bool templateSwitch)
    {
        var question = new Dictionary<string, object>
        {
            ["model"] = model,
            ["messages"] = new[] { new { role = "user", content = "Reply only OK." } },
            ["max_tokens"] = 32,
            ["stream"] = false,
            ["reasoning_effort"] = NodeApi.ReasoningOff
        };
        if (templateSwitch)
        {
            question["chat_template_kwargs"] = new { enable_thinking = false };
        }

        return question;
    }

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
