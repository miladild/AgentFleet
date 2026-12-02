namespace AgentFleet;

/// <summary>
/// Unloads a model before and after its sizes are measured and waits until the machine reports it gone, so one
/// measurement does not hold memory for the next.
/// </summary>
internal sealed partial class FitProbe
{
    private async Task TryUnloadBeforeMeasureAsync(Uri root, string model, CancellationToken cancellationToken)
    {
        try
        {
            await UnloadAsync(root, model, cancellationToken);
        }
        catch (Exception exception) when (IsFailure(exception, cancellationToken))
        {
            // A failed unload is not fatal: the measurement still runs and reports what it sees.
        }
    }

    // Polls the loaded list until the model is gone. A poll that cannot be read simply stops the waiting.
    private async Task WaitUntilUnloadedAsync(Uri root, string model, CancellationToken cancellationToken)
    {
        for (int attempt = 0; attempt < UnloadPolls; attempt++)
        {
            LoadedState? state = await ReadLoadedStateAsync(root, model, cancellationToken);
            if (state is not { Listed: true })
            {
                return;
            }

            await Task.Delay(UnloadPollDelay, cancellationToken);
        }
    }

    // Asks Ollama to drop this one model from memory. Other loaded models are left alone.
    private async Task UnloadAsync(Uri root, string model, CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, new Uri(root, "api/generate"))
        {
            Content = JsonContent.Create(new { model, keep_alive = 0 })
        };
        using HttpResponseMessage response = await client.SendAsync(request, cancellationToken);
    }

    // Runs after every measurement, including failed and cancelled ones. It uses its own short timeout so a cancelled
    // caller still gets the model unloaded, and it ignores errors because there is nothing left to report them to.
    private async Task UnloadAfterMeasureAsync(Uri root, string model)
    {
        try
        {
            using CancellationTokenSource timeout = new(FinalUnloadTimeout);
            await UnloadAsync(root, model, timeout.Token);
        }
        catch (Exception)
        {
            // Ignored on purpose: see the comment above.
        }
    }
}
