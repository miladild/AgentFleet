using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// Finds a few of the project's existing tests for the step prompt. A small model writes a new test better when it can copy the
/// project's own test, so the step prompt names a few existing ones. The same folder must always give the same list, so every
/// order below is fixed.
/// </summary>
internal static class PlanExistingTests
{
    /// <summary>The most existing tests the prompt names.</summary>
    internal const int Limit = 3;

    /// <summary>The largest test file that is considered; a bigger file is skipped.</summary>
    internal const long MaxBytes = 200_000;

    /// <summary>How many characters at the start of a file are read to decide whether it is a project test.</summary>
    internal const int HeadChars = 4000;

    private static readonly string[] FolderNames = ["test", "tests", "__tests__", "spec"];

    // An import or require of a project file: a relative path, which starts with a dot.
    private static readonly Regex ImportOfProjectFile = new(@"\b(?:from|import|require)\b\s*\(?\s*['""]\.{1,2}/", RegexOptions.Compiled);

    /// <summary>Returns up to <see cref="Limit"/> project test files, relative to the folder, that import project code, in a fixed order.</summary>
    /// <param name="folder">The project folder to search, or null when the plan has none.</param>
    /// <param name="ownFiles">The files the step writes itself, which are never offered as examples.</param>
    internal static IReadOnlyList<string> Find(string? folder, IEnumerable<string> ownFiles)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            return [];
        }

        try
        {
            string root = Path.GetFullPath(folder);
            // The files the step writes itself are not examples of what to copy.
            var excluded = new HashSet<string>(ownFiles.Select(path => path.Replace('\\', '/')), StringComparer.OrdinalIgnoreCase);
            var candidates = new List<string>();
            AddFilesInNamedFolders(root, excluded, candidates);
            AddTopLevelTestFiles(root, excluded, candidates);
            return RankByImports(root, candidates);
        }
        catch (Exception exception) when (FileErrors.IsExpected(exception))
        {
            return [];
        }
    }

    // Only the named folders, one level deep, and only files directly inside them. A link is skipped.
    private static void AddFilesInNamedFolders(string root, HashSet<string> excluded, List<string> candidates)
    {
        foreach (string directory in Directory.EnumerateDirectories(root))
        {
            string folderName = Path.GetFileName(directory);
            if (!FolderNames.Contains(folderName, StringComparer.OrdinalIgnoreCase) || LinkedPaths.HasLinkedPathComponent(root, directory))
            {
                continue;
            }

            foreach (string file in Directory.EnumerateFiles(directory))
            {
                AddIfUsable(root, file, folderName + "/" + Path.GetFileName(file), excluded, candidates);
            }
        }
    }

    // Top-level test and spec files, by name.
    private static void AddTopLevelTestFiles(string root, HashSet<string> excluded, List<string> candidates)
    {
        foreach (string file in Directory.EnumerateFiles(root))
        {
            string name = Path.GetFileName(file);
            if (name.Contains(".test.", StringComparison.OrdinalIgnoreCase) || name.Contains(".spec.", StringComparison.OrdinalIgnoreCase))
            {
                AddIfUsable(root, file, name, excluded, candidates);
            }
        }
    }

    private static IReadOnlyList<string> RankByImports(string root, List<string> candidates) =>
        candidates
            .Select(relative => (Relative: relative, Imports: ImportsAndNamesTests(root, relative)))
            .OrderByDescending(item => item.Imports)
            .ThenBy(item => item.Relative, StringComparer.Ordinal)
            .Take(Limit)
            .Select(item => item.Relative)
            .ToArray();

    private static void AddIfUsable(string root, string file, string relative, HashSet<string> excluded, List<string> candidates)
    {
        if (excluded.Contains(relative) || LinkedPaths.HasLinkedPathComponent(root, file) || new FileInfo(file).Length > MaxBytes)
        {
            return;
        }

        candidates.Add(relative);
    }

    // Reads only the start of the file, so the result does not depend on how long the rest of it is.
    private static bool ImportsAndNamesTests(string root, string relative)
    {
        using var reader = new StreamReader(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        var buffer = new char[HeadChars];
        string head = new(buffer, 0, reader.ReadBlock(buffer, 0, buffer.Length));
        return ImportOfProjectFile.IsMatch(head) &&
            (head.Contains("test", StringComparison.OrdinalIgnoreCase) || head.Contains("describe", StringComparison.OrdinalIgnoreCase));
    }
}
