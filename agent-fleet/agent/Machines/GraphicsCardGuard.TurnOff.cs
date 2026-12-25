namespace AgentFleet;

/// <summary>
/// Turning off an engine that no machine uses any more, without ending an answer in the middle: looking for open requests and unloading
/// are one step under the computer's gate, so no request can begin between the two.
/// </summary>
internal sealed partial class GraphicsCardGuard
{
    /// <summary>
    /// Runs an unload while the fleet has no request on its way to that server, and lets no new one through until the unload has ended.
    /// Returns null when it was run, otherwise why it was not, in words that can follow a colon, without the last full stop. A request
    /// counts here until its answer starts; one that is still being streamed is for the unload itself to look at.
    /// </summary>
    /// <param name="root">The server's root address.</param>
    /// <param name="isOllama">True for an Ollama. A request to any Ollama of that computer then counts, whichever port it has.</param>
    /// <param name="unload">Turns the server off. It must send no request through this guard, which would wait for itself.</param>
    /// <param name="cancellationToken">Cancels the wait for the gate.</param>
    public async Task<string?> TurnOffAsync(Uri root, bool isOllama, Func<Task> unload, CancellationToken cancellationToken)
    {
        ComputerState computer = StateOf(root);
        await computer.Gate.WaitAsync(cancellationToken);
        try
        {
            // An Ollama request that needs no check does not wait at the gate, except while someone holds the whole card. So an Ollama
            // is turned off under such a hold, announced before the open requests are looked at (see LeaseWithoutCheck).
            LabJobHold? hold = isOllama ? new LabJobHold("an Ollama on the same computer is being turned off", asksOllama: false) : null;
            LabJobHold? labJob = hold is null ? computer.LabJob : computer.TryHold(hold);
            if (labJob is not null)
            {
                return $"the graphics card is in use: {labJob.Requests.Server}";
            }

            try
            {
                bool asked = isOllama
                    ? computer.Ollama.Any || computer.UncheckedOllama.Any
                    : computer.Engine(root.Port, LabelAt(root)).Any;
                if (asked)
                {
                    return "the fleet is sending it a request right now";
                }

                // Shared is enough: it is refused while another fleet process has the card for an engine or a lab job, and keeps one from
                // taking it now, while this process's own requests to other servers are no obstacle.
                bool free = computer.TryTakeCardLock(alone: false, out CardLockHold? cardLock);
                using (cardLock)
                {
                    if (!free)
                    {
                        return "another copy of the fleet's backend on the same computer is using the graphics card";
                    }

                    await unload();
                    return null;
                }
            }
            finally
            {
                if (hold is not null)
                {
                    computer.Release(hold);
                }
            }
        }
        finally
        {
            computer.Gate.Release();
        }
    }
}
