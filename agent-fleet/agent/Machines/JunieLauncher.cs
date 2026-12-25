using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>A Junie Local program found in its install folder.</summary>
/// <param name="Executable">The program's full path. It is never sent to a caller of the API.</param>
/// <param name="Folder">The version folder the program sits in, which is where it is run.</param>
/// <param name="Version">The version, such as 0.4.6.</param>
internal sealed record JunieProgram(string Executable, string Folder, string Version);

/// <summary>
/// Starts Junie Local's gateway on this computer when the owner asks for it, and never by itself: nothing in the fleet calls it
/// except the start request of the machines list. The request carries nothing that picks what runs. The program is the one in
/// the version folder that Junie Local's own install names, found from the folder its settings file is in. Its arguments are the
/// constants "control" and "start", it is run with no shell and no window, and it gets no engine key in its environment.
/// <list type="bullet">
/// <item>Only a Junie Local machine whose address is on this computer, at the port Junie Local's own settings name for its
/// gateway, can be started. Anything else is refused and nothing is run.</item>
/// <item>Nothing is run while the gateway already answers, while another start is under way, or within five minutes of the last
/// one, so a button pressed twice, or a script, cannot start programs over and over.</item>
/// <item>After the program has run, the gateway is asked for its model list (it answers in milliseconds once it is up, and stays up
/// when its model unloads) about every two seconds for about ninety seconds, to see that the start worked.</item>
/// <item>Once the program is run, the start goes on to its end whether or not anyone still waits for it, and the graphics card stays
/// reserved for it: until the gateway listens, nothing else can tell that a model is about to be loaded. The reservation is on disk too,
/// for the backend that comes after this one when this one stops in the meantime (see <see cref="CardReservationFile"/>).</item>
/// </list>
/// Every outcome is a sentence that names the machine and no path, address or key, and nothing the program printed is read.
/// </summary>
internal sealed class JunieLauncher(EngineControlSeams seams)
{
    private const string CurrentFile = "current";
    private const string VersionsFolder = "versions";

    // The longest a version is written: up to four numbers of up to four digits, such as 0.4.6. Anything else names no version
    // folder, so nothing taken from the file can climb out of the install folder.
    private static readonly Regex PlainVersion = new(@"\A[0-9]{1,4}(\.[0-9]{1,4}){1,3}\z", RegexOptions.CultureInvariant);

    private static readonly string[] StartArguments = ["control", "start"];

    // The start command only starts the gateway and returns; a minute is far more than it needs, and one that has not finished by
    // then is stuck.
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(60);

    // How long, and how often, the gateway is asked whether it answers after the start command has finished.
    private static readonly TimeSpan AnswerWindow = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan AnswerEvery = TimeSpan.FromSeconds(2);

    // How much longer the graphics card is kept for a gateway that has not answered within the window and may still be loading.
    private static readonly TimeSpan LateAnswerWindow = TimeSpan.FromMinutes(3);

    /// <summary>The longest that a start can take, from the moment its program is run until the card is no longer kept for it.</summary>
    internal static readonly TimeSpan LongestStart = StartTimeout + AnswerWindow + LateAnswerWindow;

    // Two starts are at least this far apart.
    private static readonly TimeSpan StartInterval = TimeSpan.FromMinutes(5);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private long? _lastStart;

    private TimeProvider Time => seams.Time ?? TimeProvider.System;

    /// <summary>The file name of Junie Local's program in a version folder.</summary>
    internal static string ProgramName => OperatingSystem.IsWindows() ? "junie-local.exe" : "junie-local";

    /// <summary>
    /// Junie Local's install folder: the folder its settings file is in. Null when that cannot be told safely: the settings path has
    /// no folder or is not a full path, or (when FLEET_JUNIE_SETTINGS does not name the file) the folder is not inside this user's
    /// own profile.
    /// </summary>
    internal static string? InstallRoot()
    {
        try
        {
            string? folder = Path.GetDirectoryName(JunieSettings.PathToFile());
            if (string.IsNullOrEmpty(folder) || !Path.IsPathFullyQualified(folder))
            {
                return null;
            }

            bool named = Environment.GetEnvironmentVariable(NodeApi.JunieSettingsVariable)?.Trim() is { Length: > 0 };
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return named || (profile.Length > 0 && IsUnder(profile, Path.GetFullPath(folder))) ? folder : null;
        }
        catch (Exception exception) when (exception is IOException or ArgumentException or NotSupportedException)
        {
            // A settings path that is not a usable path names no install folder.
            return null;
        }
    }

    /// <summary>
    /// The program of the installed version, found only in the install folder. The version the "current" file names is used when it
    /// is a plain version (at most 64 bytes of numbers and dots) whose folder holds the program and whose install marker is
    /// there; a "current" file that says anything else, or names a version that is not complete, gives nothing. With no "current"
    /// file the highest version that is complete is used. Neither the program nor its version folder may be a link.
    /// </summary>
    /// <param name="installRoot">Junie Local's install folder.</param>
    internal static JunieProgram? FindProgram(string installRoot)
    {
        try
        {
            string root = Path.GetFullPath(installRoot);
            if (!Directory.Exists(Path.Combine(root, VersionsFolder)))
            {
                return null;
            }

            (bool exists, string? named) = ReadCurrent(root);
            if (exists)
            {
                return named is null ? null : Complete(root, named);
            }

            return Directory.EnumerateDirectories(Path.Combine(root, VersionsFolder))
                .Select(folder => Path.GetFileName(folder))
                .Where(name => PlainVersion.IsMatch(name))
                .Select(name => Complete(root, name))
                .OfType<JunieProgram>()
                .OrderByDescending(program => Version.Parse(program.Version))
                .FirstOrDefault();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // An install that cannot be read is an install the fleet does not start from.
            return null;
        }
    }

    /// <summary>What the fleet can do about starting this machine's engine, read from files only: nothing is run and nothing asked.</summary>
    /// <param name="node">The machine.</param>
    public EngineStartInfo Describe(FleetNodeDefinition node) =>
        Check(node) is { Program: { } program } ? new EngineStartInfo(true, program.Version) : EngineStartInfo.None;

    /// <summary>True when something answers at the machine's address: the gateway is up (even if it refuses the key).</summary>
    /// <param name="node">The machine.</param>
    /// <param name="cancellationToken">Cancels the question.</param>
    public async Task<bool> AnswersAsync(FleetNodeDefinition node, CancellationToken cancellationToken) =>
        await AskAsync(node, cancellationToken) is not null;

    /// <summary>
    /// Starts the gateway when the fleet may, and says what happened. Never throws for a start that fails. The program is not run when
    /// the machine is not one the fleet can start, when the gateway already answers, when another start is under way, or within five
    /// minutes of the last one.
    /// </summary>
    /// <param name="node">The machine.</param>
    /// <param name="cancellationToken">Cancels the start until the program is run, and after that only the caller's own wait.</param>
    /// <param name="whenLeftAlone">Gets the outcome of a start that went on after its caller stopped waiting.</param>
    public async Task<EngineStartResult> StartAsync(
        FleetNodeDefinition node, CancellationToken cancellationToken, Action<EngineStartResult>? whenLeftAlone = null)
    {
        (JunieProgram? program, string? refusal) = Check(node);
        if (program is null)
        {
            return Refused(refusal!);
        }

        string who = $"Junie Local for machine \"{node.Name}\"";
        if (!await _gate.WaitAsync(TimeSpan.Zero, cancellationToken))
        {
            return Refused($"Did not start {who}: a start is already under way.");
        }

        CardLease? lease = null;
        Task<EngineStartResult>? start = null;
        try
        {
            if (_lastStart is { } last && Time.GetElapsedTime(last) < StartInterval)
            {
                return Refused($"Did not start {who}: it was started less than five minutes ago. Wait a little, then try again.");
            }

            if (await AskAsync(node, cancellationToken) is not null)
            {
                return Refused($"Did not start {who}: it already answers.");
            }

            // Its engine begins loading the model as soon as it starts: not while another model holds the card. The lease is
            // held until the gateway answers, so that no other server is asked to load one meanwhile.
            lease = seams.CardGuard is { } cardGuard ? await cardGuard.ForEngineAsync(node.OpenAiEndpoint, cancellationToken) : null;
            if (lease is { Verdict: { Clear: false } verdict })
            {
                return Refused($"Did not start {who}: {verdict.Reason}");
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (seams.Stopping.IsCancellationRequested)
            {
                return Refused($"Did not start {who}: the backend is shutting down.");
            }

            start = RunToTheEndAsync(node, program, who, lease);
        }
        finally
        {
            // From here on the start itself lets go of both.
            if (start is null)
            {
                lease?.Dispose();
                _gate.Release();
            }
        }

        try
        {
            return await start.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _ = TellLaterAsync(start, whenLeftAlone);
            throw;
        }
    }

    /// <summary>
    /// Runs a program with fixed arguments in a folder and waits for it, ending its process tree when the time runs out; null when it
    /// could not be started. No shell and no window, and the engine key settings are taken out of its environment. Its output is not
    /// redirected, so nothing is read or kept, and the gateway it leaves running holds no pipe of this process (as with the installer
    /// and "ollama serve" of the Ollama update). PYTHONUTF8 keeps a program written in Python from failing on a symbol in its own message.
    /// </summary>
    /// <param name="program">The program to run.</param>
    /// <param name="arguments">Its arguments, passed one by one.</param>
    /// <param name="folder">The folder to run it in.</param>
    /// <param name="timeout">How long to wait before its process tree is ended.</param>
    /// <param name="cancellationToken">Cancels the wait; the program is then left running.</param>
    internal static async Task<QuickProcess.Result?> RunProgramAsync(
        string program, IReadOnlyList<string> arguments, string folder, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(program)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = folder
        };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment["PYTHONUTF8"] = "1";
        NodeApi.RemoveKeys(start.Environment);
        Process? process;
        try
        {
            process = Process.Start(start);
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            return null;
        }

        if (process is null)
        {
            return null;
        }

        using (process)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(timeout);
            try
            {
                await process.WaitForExitAsync(limit.Token);
                return new QuickProcess.Result(process.ExitCode, string.Empty, string.Empty, TimedOut: false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                ProcessTools.KillTree(process);
                return new QuickProcess.Result(-1, string.Empty, string.Empty, TimedOut: true);
            }
        }
    }

    // Whether this machine can be started, and with which program; else the sentence that says why not.
    private static (JunieProgram? Program, string? Refusal) Check(FleetNodeDefinition node)
    {
        if (!node.IsJunie)
        {
            return (null, $"Did not start {EngineControl.LabelOf(node.Api)} for machine \"{node.Name}\": the fleet has no way to start it.");
        }

        string who = $"Junie Local for machine \"{node.Name}\"";
        if (node.IsTurnedOff)
        {
            return (null, $"Did not start {who}: the machine is turned off by its setting.");
        }

        if (!NodeApi.IsThisComputer(node.OpenAiEndpoint.Host))
        {
            return (null, $"Did not start {who}: the fleet starts it only for an address on this computer (127.0.0.1 or localhost).");
        }

        if (JunieSettings.GatewayPort() is not { } port)
        {
            return (null, $"Did not start {who}: Junie Local's own settings could not be read, so the fleet cannot tell where its gateway listens.");
        }

        if (port != node.OpenAiEndpoint.Port)
        {
            return (null, $"Did not start {who}: the machine's port is not the one Junie Local's own settings name for its gateway.");
        }

        return InstallRoot() is { } root && FindProgram(root) is { } program
            ? (program, null)
            : (null, $"Did not start {who}: Junie Local's program was not found next to its own settings, or its install is not finished.");
    }

    private static async Task TellLaterAsync(Task<EngineStartResult> start, Action<EngineStartResult>? tell)
    {
        EngineStartResult result = await start;
        tell?.Invoke(result);
    }

    // The start from the moment its program is run. It ends with an outcome and never with an error, since nobody may be waiting for it,
    // and it holds the start gate and the card's lease until then. Only the backend's own shutdown cuts it short.
    private async Task<EngineStartResult> RunToTheEndAsync(FleetNodeDefinition node, JunieProgram program, string who, CardLease? lease)
    {
        CardLease? held = lease;
        CardReservation? reservation = null;
        try
        {
            reservation = seams.CardGuard?.Reservations?.Write(NodeApi.KindOf(node.Api), node.OpenAiEndpoint.Port);
            (bool ran, EngineStartResult? failure) = await RunAsync(program, who);
            if (failure is not null)
            {
                if (ran)
                {
                    // The command may have left a gateway behind that comes up later, also when it ended with an error.
                    held = null;
                    _ = KeepCardForLateAnswerAsync(node, who, lease, reservation);
                }

                return failure;
            }

            if (await WaitForAnswerAsync(node, IsUp, AnswerWindow) is { } status)
            {
                // A refused key does not mean it is down: its key is another matter, and the machine's card says so next.
                return new EngineStartResult(EngineStartResult.Started, IsSuccess(status)
                    ? $"Started {who}: it answers and lists its model."
                    : $"Started {who}, but it refused the key (HTTP {(int)status}). {NodeApi.KeyAdvice(NodeApi.Junie)}");
            }

            held = null;
            _ = KeepCardForLateAnswerAsync(node, who, lease, reservation);
            return Failed($"Ran the start command of {who} (exit code 0), but its gateway did not answer within {AnswerWindow.TotalSeconds:0} seconds. It may still be loading: check again in a minute.");
        }
        catch (OperationCanceledException) when (seams.Stopping.IsCancellationRequested)
        {
            // The reservation on disk stays, for the backend that comes next.
            held?.Dispose();
            held = null;
            return Failed($"Stopped waiting for {who}, because the backend is shutting down. Its program was left running.");
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            seams.Logger?.LogWarning(exception, "Starting {Engine} ended with an unexpected error.", who);
            return Failed($"Could not start {who}: something went wrong; the backend's log has the details.");
        }
        finally
        {
            LetGoOfCard(held, reservation);
            _gate.Release();
        }
    }

    // A gateway that has not answered yet may load its model at any moment, so no other model gets the card before it answers (the guard
    // can then ask it) or has had ample time to.
    private async Task KeepCardForLateAnswerAsync(FleetNodeDefinition node, string who, CardLease? lease, CardReservation? reservation)
    {
        if (lease is null)
        {
            return;
        }

        try
        {
            await WaitForAnswerAsync(node, _ => true, LateAnswerWindow);
        }
        catch (OperationCanceledException) when (seams.Stopping.IsCancellationRequested)
        {
            // The backend is shutting down, and the lease ends with it. The reservation on disk stays, for the backend that comes next.
            lease.Dispose();
            return;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            seams.Logger?.LogWarning(exception, "Waiting for a late answer of {Engine} ended with an unexpected error.", who);
        }

        LetGoOfCard(lease, reservation);
    }

    // The start is over, so nothing keeps the card for it any more. The file goes first, while the lease still keeps other processes
    // from writing one of their own. Null when the card is not this caller's to let go of.
    private void LetGoOfCard(CardLease? lease, CardReservation? reservation)
    {
        if (lease is null)
        {
            return;
        }

        if (reservation is not null)
        {
            seams.CardGuard?.Reservations?.End(reservation);
        }

        lease.Dispose();
    }

    // Runs the start command: whether the program ran at all, and the failure when it did not work.
    private async Task<(bool Ran, EngineStartResult? Failure)> RunAsync(JunieProgram program, string who)
    {
        // The five minutes count from the moment the program is run; a program that could not be run at all did nothing to wait for.
        _lastStart = Time.GetTimestamp();
        QuickProcess.Result? run = seams.StartProgram is null
            ? null
            : await seams.StartProgram(program.Executable, StartArguments, program.Folder, StartTimeout, seams.Stopping);
        if (run is null)
        {
            _lastStart = null;
            return (false, Failed($"Could not start {who}: its program could not be started."));
        }

        if (run.TimedOut)
        {
            return (true, Failed($"Could not start {who}: its start command did not finish within {StartTimeout.TotalSeconds:0} seconds."));
        }

        return (true, run.ExitCode == 0 ? null : Failed($"Could not start {who}: its start command ended with exit code {run.ExitCode}."));
    }

    // Asks the gateway until its answer is one the caller accepts; null when the window is over first.
    private async Task<HttpStatusCode?> WaitForAnswerAsync(FleetNodeDefinition node, Func<HttpStatusCode, bool> accepted, TimeSpan window)
    {
        Func<TimeSpan, CancellationToken, Task> pause = seams.Pause ?? ((delay, token) => Task.Delay(delay, token));
        long began = Time.GetTimestamp();
        while (true)
        {
            if (await AskAsync(node, seams.Stopping) is { } status && accepted(status))
            {
                return status;
            }

            if (Time.GetElapsedTime(began) >= window)
            {
                return null;
            }

            await pause(AnswerEvery, seams.Stopping);
        }
    }

    // Up is a gateway that lists its model, and also one that refuses the key.
    private static bool IsUp(HttpStatusCode status) => IsSuccess(status) || status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden;

    private static bool IsSuccess(HttpStatusCode status) => (int)status is >= 200 and < 300;

    // The status of the gateway's answer to its model list, or null when nothing answered (it could not be reached, or did not reply
    // in time). The key goes only to the machine's own address, which is on this computer.
    private async Task<HttpStatusCode?> AskAsync(FleetNodeDefinition node, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(seams.CallTimeout);
        try
        {
            using HttpRequestMessage request = NodeApi.WithKey(new HttpRequestMessage(HttpMethod.Get, node.ModelsEndpoint), NodeApi.Junie);
            using HttpResponseMessage response = await seams.Client().SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            return response.StatusCode;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }

    // The "current" file: whether it is there, and the version it names (null when it names none that is a plain version).
    private static (bool Exists, string? Version) ReadCurrent(string root)
    {
        string path = Path.Combine(root, CurrentFile);
        if (Directory.Exists(path))
        {
            return (true, null);
        }

        if (!File.Exists(path))
        {
            return (false, null);
        }

        using FileStream stream = File.OpenRead(path);
        byte[] buffer = new byte[65];
        int length = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        if (length > 64)
        {
            return (true, null);
        }

        string text = Encoding.UTF8.GetString(buffer, 0, length).Trim().TrimStart('\uFEFF').Trim();
        return (true, PlainVersion.IsMatch(text) ? text : null);
    }

    // The program of this version when its install is complete (the program and its install marker are there) and neither the
    // program nor its folder is a link; else null.
    private static JunieProgram? Complete(string root, string version)
    {
        string versions = Path.Combine(root, VersionsFolder);
        string folder = Path.GetFullPath(Path.Combine(versions, version));
        string executable = Path.Combine(folder, ProgramName);
        string marker = Path.Combine(versions, $".{version}.installed");
        if (!IsUnder(root, folder) || !IsUnder(root, executable) || !Directory.Exists(folder) || !File.Exists(executable) || !File.Exists(marker))
        {
            return null;
        }

        return new DirectoryInfo(folder).LinkTarget is null && new FileInfo(executable).LinkTarget is null
            ? new JunieProgram(executable, folder, version)
            : null;
    }

    private static bool IsUnder(string folder, string path) =>
        path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, PathComparison.Comparison);

    private static EngineStartResult Refused(string message) => new(EngineStartResult.Refused, message);

    private static EngineStartResult Failed(string message) => new(EngineStartResult.Failed, message);
}
