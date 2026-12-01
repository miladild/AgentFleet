using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// Measures how one model behaves on one Ollama machine at a given context size, and recommends a context size from
/// those measurements. It only ever looks at the model it was given; it never chooses or ranks models.
/// </summary>
internal sealed partial class FitProbe(HttpClient client)
{
    private const int UnloadPolls = 10;
    private static readonly TimeSpan UnloadPollDelay = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan FinalUnloadTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Loads the model at one context size, measures a short reply, and unloads the model again. The unload always
    /// runs, even when the measurement fails or is cancelled, and no other loaded model is touched.
    /// </summary>
    public async Task<FitPoint> MeasureAsync(Uri root, string model, int context, CancellationToken cancellationToken)
    {
        try
        {
            return await MeasureOnceAsync(root, model, context, cancellationToken);
        }
        finally
        {
            await UnloadAfterMeasureAsync(root, model);
        }
    }

    private async Task<FitPoint> MeasureOnceAsync(Uri root, string model, int context, CancellationToken cancellationToken)
    {
        await TryUnloadBeforeMeasureAsync(root, model, cancellationToken);
        await WaitUntilUnloadedAsync(root, model, cancellationToken);
        try
        {
            return await RequestMeasurementAsync(root, model, context, cancellationToken);
        }
        catch (Exception exception) when (IsFailure(exception, cancellationToken))
        {
            // A timeout or a broken reply is a measurement error, not a crash of the whole probe.
            return Failed(context, exception is JsonException ? "reply was not JSON" : exception is TaskCanceledException ? "timed out" : Shorten(exception.Message));
        }
    }

    // Sends the short test prompt and turns the reply into a point. Ollama refusing for lack of memory means the size
    // does not fit; any other refusal is a measurement error.
    private async Task<FitPoint> RequestMeasurementAsync(Uri root, string model, int context, CancellationToken cancellationToken)
    {
        using HttpRequestMessage chat = BuildChatRequest(root, model, context);
        using HttpResponseMessage response = await client.SendAsync(chat, cancellationToken);
        string body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            if (body.Contains("memory", StringComparison.OrdinalIgnoreCase))
            {
                return new FitPoint(context, FitStatus.DoesNotFit, null, null, null, Shorten(body));
            }

            return Failed(context, $"HTTP {(int)response.StatusCode}");
        }

        using JsonDocument reply = JsonDocument.Parse(body);
        (double? tokensPerSecond, double? loadSeconds) = ReadSpeed(reply.RootElement);
        double? gpuShare = await MeasureGpuShareAsync(root, model, cancellationToken);
        return new FitPoint(context, FitStatus.Ok, gpuShare, tokensPerSecond, loadSeconds, null);
    }

    private static HttpRequestMessage BuildChatRequest(Uri root, string model, int context)
    {
        string nonce = Guid.NewGuid().ToString("D");
        return new HttpRequestMessage(HttpMethod.Post, new Uri(root, "api/chat"))
        {
            Content = JsonContent.Create(new
            {
                model,
                messages = new[]
                {
                    new { role = "user", content = $"Ref {nonce}. Count from 1 to 60 separated by commas and write nothing else." }
                },
                stream = false,
                think = false,
                keep_alive = "1m",
                options = new { num_ctx = context, num_predict = 64 }
            })
        };
    }

    private static (double? TokensPerSecond, double? LoadSeconds) ReadSpeed(JsonElement reply)
    {
        long? evalCount = ReadLong(reply, "eval_count");
        long? evalDuration = ReadLong(reply, "eval_duration");
        long? loadDuration = ReadLong(reply, "load_duration");

        double? tokensPerSecond = evalCount is > 0 && evalDuration is > 0
            ? evalCount.Value / (evalDuration.Value / 1e9)
            : null;
        double? loadSeconds = loadDuration is long load ? load / 1e9 : null;
        return (tokensPerSecond, loadSeconds);
    }

    private async Task<double?> MeasureGpuShareAsync(Uri root, string model, CancellationToken cancellationToken)
    {
        try
        {
            LoadedState? state = await ReadLoadedStateAsync(root, model, cancellationToken);
            if (state is not { Listed: true, Size: > 0 } listed)
            {
                return null;
            }

            return Math.Clamp((double)listed.SizeVram / listed.Size, 0, 1);
        }
        catch (Exception exception) when (IsFailure(exception, cancellationToken))
        {
            return null;
        }
    }

    // Cancellation ends the work quietly; any other exception is a failure the caller reports or records.
    private static bool IsFailure(Exception exception, CancellationToken cancellationToken) =>
        exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested;

    private static FitPoint Failed(int context, string detail) => new(context, FitStatus.Error, null, null, null, Shorten(detail));

    private static string Shorten(string text)
    {
        string trimmed = text.Trim();
        return trimmed.Length <= 200 ? trimmed : trimmed[..200];
    }
}
