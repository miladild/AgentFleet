namespace AgentFleet;

/// <summary>
/// Looks after one training runner while it has the graphics card, and says when it has to be ended: when the card is nearly full, for
/// example because a program the fleet does not know loaded a model on it, or when the runner has gone quiet. It ends nothing itself.
/// </summary>
/// <param name="readMemory">Reads the card's memory; null when it is never read, and then only the silence counts.</param>
/// <param name="clock">The clock the looks are spaced on.</param>
internal sealed class ModelLabRunnerWatch(Func<CancellationToken, Task<CardMemoryReading>>? readMemory, TimeProvider clock)
{
    /// <summary>
    /// The memory that must stay free. With less, the driver starts to move graphics memory into the computer's normal memory, which slows
    /// the training down many times and can freeze the computer.
    /// </summary>
    public const int ReserveMiB = 512;

    /// <summary>The time between two looks.</summary>
    public static readonly TimeSpan LookEvery = TimeSpan.FromSeconds(15);

    /// <summary>How long a runner may write nothing. It is long because a first download of a model writes nothing until it is there.</summary>
    public static readonly TimeSpan QuietLimit = TimeSpan.FromMinutes(30);

    // One nearly full reading can be a short peak.
    private const int FullLooksToEnd = 2;

    // The silence is counted in looks and not by the clock, so that a computer that slept does not end a healthy run.
    private static readonly int QuietLooksToEnd = (int)(QuietLimit / LookEvery);

    private long _lastLook = clock.GetTimestamp();
    private string? _lastOutput;
    private int _fullLooks;
    private int _quietLooks;

    /// <summary>Looks at the card and the runner when it is time to, and gives the reason to end the runner, or null when there is none.</summary>
    /// <param name="output">What the runner has written so far, or the last part of it. Any change counts as progress.</param>
    public async Task<string?> LookAsync(Func<string> output)
    {
        if (clock.GetElapsedTime(_lastLook) < LookEvery)
        {
            return null;
        }

        _lastLook = clock.GetTimestamp();
        return await CardProblemAsync() ?? QuietProblem(output());
    }

    // A read that failed says nothing: it is not a bad reading, and it does not make up for one either.
    private async Task<string?> CardProblemAsync()
    {
        if (readMemory is null || (await readMemory(CancellationToken.None)).Memory is not { } memory)
        {
            return null;
        }

        _fullLooks = memory.FreeMiB < ReserveMiB ? _fullLooks + 1 : 0;
        return _fullLooks < FullLooksToEnd
            ? null
            : $"The graphics card was nearly full ({memory.UsedMiB} of {memory.TotalMiB} MiB in use), so the lab ended the run: a full graphics card " +
              "can freeze or restart the computer. Close other programs that use the card, or choose smaller settings, then start the job again.";
    }

    private string? QuietProblem(string output)
    {
        _quietLooks = output == _lastOutput ? _quietLooks + 1 : 0;
        _lastOutput = output;
        return _quietLooks < QuietLooksToEnd
            ? null
            : $"The run wrote nothing for {QuietLimit.TotalMinutes:0} minutes, so the lab ended it to give the graphics card back. It may have hung, or a " +
              "download was very slow. Look at the end of its log, then start the job again.";
    }
}
