namespace AgentFleet;

/// <summary>The files a test run left in the project folder that may be removed, or why nothing may be (see TestRunLeftovers).</summary>
internal sealed record LeftoverPlan(IReadOnlyList<string> Remove, bool Fallback, string? Reason);

/// <summary>The names a test run removed from the project and, when none were removed, why the listing could not be used.</summary>
internal sealed record LeftoverRemoval(IReadOnlyList<string> Removed, string? Skipped);

/// <summary>
/// The files a test run creates in the project folder and that nothing in the plan wants: data files, reports and caches a test
/// writes next to the code. A test run that leaves them behind would have a passing check sent back for them (see StepAcceptance.Unlisted).
/// The runner lists the untracked files git sees before the run and after it; the files only in the second list are the run's.
/// Anything doubtful removes nothing, and the existing rule for unlisted files applies.
/// </summary>
internal static class TestRunLeftovers
{
    /// <summary>More files than this in one run is a bigger change than a test's output, so nothing is removed.</summary>
    internal const int MaxRemovedFiles = 500;

    private static readonly StringComparison Comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>The data-file extensions a file with a generated id in its name may have to count as scratch (never a source extension).</summary>
    private static readonly HashSet<string> DataExtensions = new([".json", ".tmp", ".log", ".txt", ".db", ".sqlite", ".lock", ".csv"], StringComparer.OrdinalIgnoreCase);

    private static readonly StringComparer Comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>
    /// The files to remove: those in the listing after the run and not the listing before it, less the dependency and version-control
    /// folders, incidental files and files the plan names. Paths are relative to the project folder. Falls back, removing nothing, when
    /// either listing is missing, when a file would be outside the project folder, or when more than <see cref="MaxRemovedFiles"/> remain.
    /// </summary>
    internal static LeftoverPlan Plan(string projectRoot, IReadOnlyList<string>? before, IReadOnlyList<string>? after, IEnumerable<string>? plannedPaths)
    {
        if (before is null || after is null)
        {
            return Fallback("The untracked files were not listed before or after the run.");
        }

        var known = new HashSet<string>(before.Select(Slash), Comparer);
        string[] created = [.. after.Select(Slash).Where(file => !known.Contains(file))];
        if (created.FirstOrDefault(file => !IsInside(projectRoot, file)) is { } outside)
        {
            return Fallback($"A file the run created is not inside the project folder: {outside}.");
        }

        // A name with a backslash is a real file name on a Unix machine, not a folder step: turning it into a slash would name another
        // file (perhaps a tracked one), so such names are never removed.
        HashSet<string> withBackslash = new(after.Where(file => !HasNoBackslash(file)).Select(Slash), Comparer);
        created = [.. created.Where(file => !withBackslash.Contains(file))];

        string[] planned = [.. (plannedPaths ?? [])];
        string[] remove = [.. created.Where(file => !IsProtected(projectRoot, file, planned))];
        if (remove.Length > MaxRemovedFiles)
        {
            return Fallback($"The run created {remove.Length} files, more than {MaxRemovedFiles}, so none is removed.");
        }

        return new LeftoverPlan(remove, false, null);
    }

    /// <summary>
    /// Removes the files, with the folders they leave empty, through <paramref name="deleteOne"/> (the project folder's own delete when null;
    /// it takes a full path and reports whether it removed something). A file in <paramref name="before"/> is never removed, and a folder
    /// that held a file before the run, or still holds one, stays. Returns the files removed.
    /// </summary>
    internal static IReadOnlyList<string> Remove(string projectRoot, IReadOnlyList<string> files, IReadOnlyList<string> before, Func<string, bool>? deleteOne = null)
    {
        Func<string, bool> delete = deleteOne ?? DeleteLocal;
        var known = new HashSet<string>(before.Select(Slash), Comparer);
        var removed = new List<string>();
        foreach (string file in files)
        {
            if (!HasNoBackslash(file) || known.Contains(Slash(file)) || !IsInside(projectRoot, file))
            {
                continue;
            }

            if (delete(FullPath(projectRoot, file)))
            {
                removed.Add(file);
            }
        }

        // The deepest folders first, so a folder emptied by its own folder's removal goes too.
        string[] folders = [.. removed.SelectMany(Ancestors).Distinct(Comparer).OrderByDescending(folder => folder.Count(character => character == '/'))];
        foreach (string folder in folders)
        {
            string prefix = folder + "/";
            if (known.Any(file => file.StartsWith(prefix, Comparison)))
            {
                continue;
            }

            delete(FullPath(projectRoot, folder));
        }

        return removed;
    }

    /// <summary>
    /// The same removal as <see cref="Remove"/> with the same rules (never a file listed in <paramref name="before"/>, never a name with a
    /// backslash, never a path outside the project folder, and a folder that held a file before the run stays), but the files go in one
    /// batch through <paramref name="deleteBatch"/> and then the emptied folders in a second, instead of one call per file. The batch takes
    /// full paths and returns the files it removed. Returns the files removed, relative to the project folder.
    /// </summary>
    internal static async Task<IReadOnlyList<string>> RemoveAsync(string projectRoot, IReadOnlyList<string> files, IReadOnlyList<string> before,
        Func<IReadOnlyList<string>, IReadOnlyList<string>, CancellationToken, Task<IReadOnlyList<string>>> deleteBatch, CancellationToken cancellationToken)
    {
        var known = new HashSet<string>(before.Select(Slash), Comparer);
        string[] allowed = [.. files.Where(file => HasNoBackslash(file) && !known.Contains(Slash(file)) && IsInside(projectRoot, file)).Distinct(Comparer)];
        if (allowed.Length == 0)
        {
            return [];
        }

        var relativeByFull = new Dictionary<string, string>(Comparer);
        foreach (string file in allowed)
        {
            relativeByFull.TryAdd(FullPath(projectRoot, file), file);
        }

        IReadOnlyList<string> removedFull = await deleteBatch([.. relativeByFull.Keys], [], cancellationToken);
        string[] removed = [.. removedFull.Where(relativeByFull.ContainsKey).Select(full => relativeByFull[full]).Distinct(Comparer)];
        if (removed.Length == 0)
        {
            return removed;
        }

        // The deepest folders first, so a folder emptied by its own folder's removal goes too.
        string[] folders = [.. removed.SelectMany(Ancestors).Distinct(Comparer)
            .Where(folder => !known.Any(file => file.StartsWith(folder + "/", Comparison)))
            .OrderByDescending(folder => folder.Count(character => character == '/'))];
        if (folders.Length > 0)
        {
            await deleteBatch([], [.. folders.Select(folder => FullPath(projectRoot, folder))], cancellationToken);
        }

        return removed;
    }

    /// <summary>
    /// Of the new files a passed step left that no step of the plan names, the ones that are certainly scratch: inside a tmp or temp
    /// folder, named like debug output (debug.*, or debug, scratch or test followed by digits, such as test3.json), or a data file
    /// (json, tmp, log, txt, db, sqlite, lock, csv) with a generated id in its name (a GUID, 32 hex digits or a long number). Dependency and
    /// version-control folders, the fleet's own files and anything that is not a plain path inside the project folder are never
    /// returned. Paths are relative to the project folder, with forward slashes.
    /// </summary>
    internal static IReadOnlyList<string> ScratchFiles(string projectRoot, IEnumerable<string> newUnlistedFiles) =>
        [.. newUnlistedFiles.Select(Slash).Where(file => IsInside(projectRoot, file) && !UnlistedFileRules.IsFleetOrDependencyPath(file) && IsScratchFile(file))];

    // Scratch by place (a tmp or temp folder) or by name (debug.*, or debug, scratch or test followed by digits only before the extension).
    private static bool IsScratchFile(string relative)
    {
        if (RepairLadder.IsInScratchFolder(relative))
        {
            return true;
        }

        string name = Path.GetFileName(relative);
        if (RepairLadder.HasGeneratedId(name) && DataExtensions.Contains(Path.GetExtension(name)))
        {
            return true;
        }

        string stem = name.Contains('.') ? name[..name.IndexOf('.')] : name;
        if (stem.Equals("debug", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (string prefix in new[] { "debug", "scratch", "test" })
        {
            if (stem.Length > prefix.Length && stem.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && stem[prefix.Length..].All(char.IsAsciiDigit))
            {
                return true;
            }
        }

        return false;
    }

    private static LeftoverPlan Fallback(string reason) => new([], true, reason);

    private static bool HasNoBackslash(string path) => !path.Contains('\\');

    private static string Slash(string path) => path.Replace('\\', '/');

    private static string FullPath(string root, string relative) =>
        Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));

    // The folders above a file, nearest first, without the project folder itself.
    private static IEnumerable<string> Ancestors(string relative)
    {
        string[] parts = Slash(relative).Split('/');
        for (int depth = parts.Length - 1; depth > 0; depth--)
        {
            yield return string.Join('/', parts[..depth]);
        }
    }

    // A path the run's files may use: relative, with no drive, no stream name and no step up out of the folder, and inside the folder.
    private static bool IsInside(string root, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || relative.Contains(':') || relative.StartsWith('/') || relative.StartsWith('\\') ||
            Path.IsPathRooted(relative) || Slash(relative).Split('/').Any(part => part == ".."))
        {
            return false;
        }

        try
        {
            string folder = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return FullPath(root, relative).StartsWith(folder, Comparison);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
        {
            return false;
        }
    }

    // A file the plan names (a file, a folder it is in, or a pattern it matches), or one the fleet or a dependency tool owns.
    private static bool IsProtected(string root, string relative, string[] planned) =>
        UnlistedFileRules.IsFleetOrDependencyPath(relative) || RepairLadder.IsIncidentalFile(relative) ||
        planned.Any(declared => FleetPlanContext.Names(declared, FullPath(root, relative)));

    // The project folder's own removal for a path on this machine: a file, or an empty folder. Anything else is left alone.
    private static bool DeleteLocal(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
                return true;
            }

            if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
            {
                Directory.Delete(path);
                return true;
            }
        }
        catch (Exception exception) when (FileErrors.IsExpected(exception))
        {
            return false;
        }

        return false;
    }
}
