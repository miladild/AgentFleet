using System.Text;
using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// Runs one pull job from start to finish: it sends the request, applies the streamed progress and records the
/// outcome.
/// </summary>
internal sealed partial class ModelPullService
{
    private async Task RunAsync(Job job)
    {
        _logger.LogInformation("Downloading {Model} onto {Machine}.", job.Model, job.Root);
        try
        {
            // The health client has no overall timeout: a big model can take an hour on a slow line.
            HttpClient client = _httpClientFactory.CreateClient(FleetHealthMonitor.HttpClientName);
            using var request = PullRequest(job);
            using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, job.Cancellation.Token);
            if (!response.IsSuccessStatusCode)
            {
                await FailWithReasonAsync(job, response);
                return;
            }

            await ApplyPullLinesAsync(job, response);
            job.Complete();
        }
        catch (OperationCanceledException) when (job.Cancellation.IsCancellationRequested)
        {
            job.Cancel();
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or JsonException)
        {
            job.Fail($"Could not reach Ollama at {job.Root}: {exception.Message}");
        }
        finally
        {
            ModelPullStatus final = job.Snapshot();
            _logger.LogInformation("Download of {Model} onto {Machine}: {State}{Error}.",
                final.Model, final.Url, final.State, final.Error is null ? string.Empty : $" ({final.Error})");
            Finished?.Invoke(final);
        }
    }
}
