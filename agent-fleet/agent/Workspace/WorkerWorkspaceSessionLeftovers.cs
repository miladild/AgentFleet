using System.Text;

namespace AgentFleet;

/// <summary>
/// Removing the files a test run left behind in the worker's copy of the project, many at a time: one remote command per batch
/// instead of one SFTP round trip per file.
/// </summary>
internal sealed partial class WorkerWorkspaceSession
{
    /// <summary>How many paths one remote command carries, so its text stays far below any command length limit.</summary>
    internal const int LeftoverBatchSize = 100;

    /// <summary>
    /// Removes files, then folders that are empty, in the worker's copy of the project. The paths are on the hub's side (full paths in the
    /// hub project, as the single-file delete takes them); each is turned into a project-relative path, and one that is outside the
    /// project, is not a plain relative name, or names a frozen test file is skipped. Each batch is one remote command that is given the
    /// relative paths quoted for the worker's shell and refuses, on the worker, anything that is a link or resolves outside the project
    /// folder. Returns the files that were removed, as the hub paths that were passed in.
    /// </summary>
    public async Task<IReadOnlyList<string>> DeleteLeftoverBatchAsync(IReadOnlyList<string> files, IReadOnlyList<string> folders, CancellationToken cancellationToken)
    {
        Dictionary<string, string> fileNames = LeftoverRelativeNames(files);
        Dictionary<string, string> folderNames = LeftoverRelativeNames(folders);
        if (fileNames.Count == 0 && folderNames.Count == 0)
        {
            return [];
        }

        Audit("delete_file");
        var removed = new List<string>();
        foreach (string[] batch in fileNames.Keys.Chunk(LeftoverBatchSize))
        {
            string output = await RunRemoteScriptAsync(BuildLeftoverDeleteCommand(_config.Platform, RemoteRoot, batch, remove: LeftoverKind.File), cancellationToken);
            foreach (string name in ParseRemoved(output, _config.Platform))
            {
                if (fileNames.TryGetValue(name, out string? hubPath))
                {
                    removed.Add(hubPath);
                }
            }
        }

        foreach (string[] batch in folderNames.Keys.Chunk(LeftoverBatchSize))
        {
            await RunRemoteScriptAsync(BuildLeftoverDeleteCommand(_config.Platform, RemoteRoot, batch, remove: LeftoverKind.EmptyFolder), cancellationToken);
        }

        return removed;
    }

    // The project-relative name of each path that may be removed, mapped back to the path given; first one wins for a repeated name.
    private Dictionary<string, string> LeftoverRelativeNames(IReadOnlyList<string> paths)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string path in paths)
        {
            // A backslash is a separator only on a Windows hub; elsewhere it is part of a name, which the caller has already refused.
            string relative = OperatingSystem.IsWindows() ? LocalRelativePath(path).Replace('\\', '/') : LocalRelativePath(path);
            if (relative.Length == 0 || !IsSafeRelative(relative) || FrozenRefusal(covering: true, path) is not null)
            {
                continue;
            }

            names.TryAdd(relative, path);
        }

        return names;
    }

    // The text a remote command printed; a test's file layer answers in place of the SSH connection.
    private async Task<string> RunRemoteScriptAsync(string commandText, CancellationToken cancellationToken)
    {
        if (_fileAccess is not null)
        {
            return await _fileAccess.RunRemoteAsync(commandText, cancellationToken);
        }

        using var command = _ssh!.CreateCommand(commandText);
        command.CommandTimeout = _commandTimeout;
        await ExecuteWithPartialOutputAsync(command, cancellationToken);
        return command.Result;
    }

    /// <summary>What a leftover-removal command takes away.</summary>
    internal enum LeftoverKind
    {
        /// <summary>Plain files.</summary>
        File,

        /// <summary>Folders with nothing in them.</summary>
        EmptyFolder
    }

    /// <summary>
    /// Builds the one command that removes a batch of project-relative paths on a Linux or a Windows worker. Every path is quoted as a
    /// literal for the worker's shell, so a space, a quote or a dollar sign in a name is just a character of the name. On the worker each
    /// path is checked before it is touched: it must be a plain file (or an empty folder), not a link, and sit inside the project folder
    /// once its parent is resolved. Removed files are printed back, NUL separated on Linux and one per line on Windows.
    /// </summary>
    internal static string BuildLeftoverDeleteCommand(string platform, string remoteRoot, IReadOnlyList<string> relativePaths, LeftoverKind remove)
    {
        if (IsWindowsPlatform(platform))
        {
            return BuildPowerShellCommand(remoteRoot, BuildWindowsLeftoverScript(relativePaths, remove));
        }

        string list = string.Join(' ', relativePaths.Select(QuotePosix));
        string guard = remove == LeftoverKind.File
            ? "[ -f \"$p\" ] && [ ! -L \"$p\" ]"
            : "[ -d \"$p\" ] && [ ! -L \"$p\" ]";
        string action = remove == LeftoverKind.File
            ? "rm -f -- \"$p\" && printf '%s\\0' \"$p\""
            : "rmdir -- \"$p\" 2>/dev/null";
        return $"cd {QuotePosix(remoteRoot)} && root=$(pwd -P) && for p in {list}; do " +
               $"if {guard}; then d=$(cd -- \"$(dirname -- \"$p\")\" 2>/dev/null && pwd -P) && case \"$d/\" in \"$root\"/*) {action};; esac; fi; done; true";
    }

    private static string BuildWindowsLeftoverScript(IReadOnlyList<string> relativePaths, LeftoverKind remove)
    {
        string list = string.Join(',', relativePaths.Select(PowerShellLiteral));
        string match = remove == LeftoverKind.File ? "-not $i.PSIsContainer" : "$i.PSIsContainer -and -not (Get-ChildItem -LiteralPath $f -Force)";
        string output = remove == LeftoverKind.File ? " Write-Output ('REMOVED:' + $p);" : string.Empty;
        return "$root = (Get-Location).ProviderPath.TrimEnd('\\'); " +
               $"foreach ($p in @({list})) {{ $f = Join-Path $root ($p -replace '/', '\\'); " +
               "$i = Get-Item -LiteralPath $f -Force -ErrorAction SilentlyContinue; " +
               $"if ($i -and {match} -and -not $i.LinkType -and $i.FullName.StartsWith($root + '\\', [StringComparison]::OrdinalIgnoreCase)) " +
               $"{{ Remove-Item -LiteralPath $f -Force -ErrorAction SilentlyContinue; if (-not (Test-Path -LiteralPath $f)) {{{output} }} }} }}";
    }

    // The names a removal command printed back: NUL separated on Linux, REMOVED: lines on Windows.
    private static IEnumerable<string> ParseRemoved(string output, string platform)
    {
        if (!IsWindowsPlatform(platform))
        {
            return output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        }

        return output.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.StartsWith("REMOVED:", StringComparison.Ordinal))
            .Select(line => line["REMOVED:".Length..]);
    }
}
