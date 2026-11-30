using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// The fixed rules of the rewrite rung (see PlanRunner's rewrite part): which project paths a whole-file rewrite may write,
/// which files a step does not list but needs to see, the size limits, and when the rung kept changing the same file.
/// Nothing here reads runner state.
/// </summary>
internal static partial class RewriteFileRules
{
    internal const int MaxRewriteFiles = 8;
    private const long MaxRewriteFileBytes = 200_000;

    // The full path of a file the step lists, or null when it is not a path inside the project.
    internal static string? RewritePath(string root, string listed)
    {
        string normal = FileRewrite.Normalize(listed);
        if (normal.Length == 0 || normal.EndsWith('/') || Path.IsPathRooted(normal) || normal.Split('/').Contains(".."))
        {
            return null;
        }

        string full = Path.GetFullPath(Path.Combine(root, normal));
        return LinkedPaths.HasLinkedPathComponent(Path.GetFullPath(root), full) ? null : full;
    }

    // The most characters of files shown to read only.
    internal const int MaxReadOnlyCharacters = 12_000;

    // A relative module specifier of a JavaScript or TypeScript import, export-from, require or dynamic import.
    [GeneratedRegex(@"(?:\bfrom\s*|\brequire\s*\(\s*|\bimport\s*\(\s*|^\s*import\s+)['""](\.{1,2}/[^'""\r\n]+)['""]", RegexOptions.Multiline)]
    private static partial Regex RelativeImport();

    private static readonly string[] ModuleEndings = ["", ".ts", ".tsx", ".js", ".jsx", ".mjs", ".cjs", "/index.ts", "/index.js"];

    // The project files the given files import by a relative path, as project-relative paths, in the order they are named.
    internal static IEnumerable<string> Imported(string root, IReadOnlyList<RewriteFile> files)
    {
        string fullRoot = Path.GetFullPath(root);
        foreach (RewriteFile file in files.Where(file => file.Text is not null))
        {
            string folder = Path.GetDirectoryName(Path.Combine(fullRoot, file.Path)) ?? fullRoot;
            foreach (Match match in RelativeImport().Matches(file.Text!))
            {
                string target = Path.GetFullPath(Path.Combine(folder, match.Groups[1].Value));
                // A TypeScript module may be imported with the .js ending it will have once built.
                IEnumerable<string> candidates = ModuleEndings.Select(ending => target + ending);
                if (target.EndsWith(".js", StringComparison.OrdinalIgnoreCase))
                {
                    candidates = candidates.Append(target[..^3] + ".ts");
                }

                if (candidates.FirstOrDefault(File.Exists) is { } found &&
                    found.StartsWith(Path.TrimEndingDirectorySeparator(fullRoot) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    yield return Path.GetRelativePath(fullRoot, found).Replace('\\', '/');
                }
            }
        }
    }

    private const int SameFileRounds = 3;

    // The one file the last rounds of the rewrite rung changed, when they all changed only it and the check got no better.
    internal static string? OnlyRewritten(IReadOnlyList<PlanRunEvent> events)
    {
        PlanRunEvent[] last = events.Where(runEvent => RepairLadder.IsVerdictRound(runEvent) && runEvent.Rung == RepairLadder.FreshRung)
            .TakeLast(SameFileRounds).ToArray();
        if (last.Length < SameFileRounds || last.Any(round => round.ChangedFiles is not { Count: 1 }) ||
            last.Select(round => round.ChangedFiles![0]).Distinct(StringComparer.OrdinalIgnoreCase).Count() != 1)
        {
            return null;
        }

        return RepairLadder.Improved(RepairLadder.FailingCount(last[^1]), RepairLadder.FailingCount(last[0])) ? null : last[0].ChangedFiles![0];
    }

    internal static string? ReadRewriteFile(string? full)
    {
        try
        {
            return full is not null && File.Exists(full) && new FileInfo(full).Length <= MaxRewriteFileBytes ? File.ReadAllText(full) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
