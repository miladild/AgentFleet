using System.Text;
using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// Builds the request that starts a pull and reads the answer it streams back: one JSON line per step, applied to
/// the job as it arrives.
/// </summary>
internal sealed partial class ModelPullService
{
    private static HttpRequestMessage PullRequest(Job job) =>
        new(HttpMethod.Post, OllamaAddress.Endpoint(job.Root, "api/pull"))
        {
            Content = new StringContent(JsonSerializer.Serialize(new { model = job.Model, stream = true }), Encoding.UTF8, "application/json")
        };

    private static async Task FailWithReasonAsync(Job job, HttpResponseMessage response)
    {
        string body = await response.Content.ReadAsStringAsync(job.Cancellation.Token);
        job.Fail(ExplainError(ReadError(body) ?? $"HTTP {(int)response.StatusCode}", job.Model));
    }

    private static async Task ApplyPullLinesAsync(Job job, HttpResponseMessage response)
    {
        await using Stream stream = await response.Content.ReadAsStreamAsync(job.Cancellation.Token);
        using var reader = new StreamReader(stream);
        string? line;
        while ((line = await reader.ReadLineAsync(job.Cancellation.Token)) is not null)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            if (!job.Apply(line))
            {
                break;
            }
        }
    }
}
