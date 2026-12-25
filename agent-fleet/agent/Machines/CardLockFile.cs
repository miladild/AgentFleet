namespace AgentFleet;

/// <summary>
/// Keeps two fleet processes on one computer (a second copy of the backend, or an old one that is still shutting down) from loading
/// models onto the same graphics card at the same time. The lock is an open file: while one process has it open for itself, no other can
/// open it, and the operating system closes it when the process ends, also after a crash. The file stays empty and is never deleted:
/// deleting it while another process opens it could leave each with a file of its own.
/// A process opens the file once, however many requests it has on their way, and closes it with the last of them. Requests to an Ollama
/// share it, also between processes, because one Ollama divides the card among its own models; an engine or a lab job has it alone.
/// </summary>
/// <param name="path">The lock file. Its folder must exist; the file is made when it is missing.</param>
internal sealed class CardLockFile(string path)
{
    // How the system says that another process has the file open: sharing and lock violation on Windows, EWOULDBLOCK elsewhere
    // (35 on macOS, 11 on Linux).
    private static readonly int[] HeldErrors = OperatingSystem.IsWindows() ? [32, 33] : OperatingSystem.IsMacOS() ? [35] : [11];

    private readonly Lock _gate = new();
    private FileStream? _file;
    private bool _alone;
    private int _holds;
    private bool _warned;

    /// <summary>The lock of this computer, the same file for every fleet process whichever user or folder it runs from.</summary>
    public static CardLockFile Shared { get; } = new(DefaultPath());

    /// <summary>Where it is logged that the file cannot be used. Not set: nowhere.</summary>
    public ILogger? Logger { get; set; }

    /// <summary>
    /// Takes the lock, or joins the hold this process already has. Null when it is in use: by another process, or by this one's own
    /// shared holds when it is asked for alone. A file that cannot be used at all is no reason to shut out every engine, because the
    /// guard's other checks still stand: that is logged once and the hold then holds nothing.
    /// </summary>
    /// <param name="alone">True to let no other process in; false to share it with others that also share it.</param>
    public CardLockHold? TryTake(bool alone)
    {
        lock (_gate)
        {
            if (_file is not null)
            {
                return alone && !_alone ? null : Hold(isFirst: false);
            }

            try
            {
                _file = Open(alone ? FileShare.None : FileShare.Read);
                _alone = alone;
                _warned = false;
                return Hold(isFirst: true);
            }
            catch (IOException exception) when (HeldErrors.Contains(exception.HResult & 0xFFFF))
            {
                return null;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                WarnOnce(exception);
                return new CardLockHold(isFirst: true);
            }
        }
    }

    // Read access is enough to lock, and it is all that another user has on the file. An existing file is opened without asking to create
    // it, because Linux refuses that for another user's file in the folder for temporary files.
    private FileStream Open(FileShare share)
    {
        try
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, share);
        }
        catch (FileNotFoundException)
        {
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.Read, share);
        }
    }

    private CardLockHold Hold(bool isFirst)
    {
        _holds++;
        return new CardLockHold(isFirst, Release);
    }

    private void Release()
    {
        lock (_gate)
        {
            if (--_holds == 0)
            {
                _file?.Dispose();
                _file = null;
            }
        }
    }

    private void WarnOnce(Exception exception)
    {
        if (!_warned)
        {
            _warned = true;
            Logger?.LogWarning(exception, "The graphics card lock file {Path} cannot be used, so another copy of the backend on this computer " +
                "is not kept from loading a model at the same time. Run only one copy, or make the file readable for this account.", path);
        }
    }

    /// <summary>
    /// The lock file of this computer, in a folder that every user of it can write to. The temporary folder of the process will not do: it
    /// can differ per user.
    /// </summary>
    internal static string DefaultPath() => Path.Combine(
        OperatingSystem.IsWindows() ? Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData) : "/tmp",
        "agentfleet-graphics-card.lock");
}

/// <summary>One request's part in the lock of <see cref="CardLockFile"/>, until it is disposed.</summary>
/// <param name="isFirst">True when this process did not have the lock before, so another one may have loaded a model since it last looked.</param>
/// <param name="release">Gives the part back. Not set: there is nothing to give back.</param>
internal sealed class CardLockHold(bool isFirst, Action? release = null) : IDisposable
{
    private Action? _release = release;

    /// <summary>True when what this process knew about the card before may be out of date.</summary>
    public bool IsFirst => isFirst;

    /// <inheritdoc/>
    public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
}
