using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentFleet;

// Plan files on disk: saving and reading plans, frozen test contents, worker baselines, and exporting a plan to the project folder.
internal sealed partial class FleetPlanStore
{
    // The accepted bytes of a frozen test file, named by their SHA-256 (upper case hex), so a restore never depends on the hub copy.
    internal string SaveFrozenContent(string planId, byte[] bytes)
    {
        if (!IsValidId(planId)) throw new ArgumentException("Invalid plan id.", nameof(planId));
        string hash = Convert.ToHexString(SHA256.HashData(bytes));
        string folder = FrozenContentDirectory(planId);
        string path = Path.Combine(folder, hash);
        string temporary = path + ".tmp";
        lock (_lock)
        {
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(temporary, bytes);
            File.Move(temporary, path, overwrite: true);
        }

        return hash;
    }

    // A stored copy is trusted only when its bytes still hash to its name; anything else is treated as absent.
    internal byte[]? ReadFrozenContent(string planId, string sha256)
    {
        if (!IsValidId(planId) || sha256.Length != 64 || !sha256.All(character => character is >= '0' and <= '9' or >= 'A' and <= 'F'))
        {
            return null;
        }

        string path = Path.Combine(FrozenContentDirectory(planId), sha256);
        lock (_lock)
        {
            try
            {
                if (!File.Exists(path)) return null;
                byte[] bytes = File.ReadAllBytes(path);
                return Convert.ToHexString(SHA256.HashData(bytes)) == sha256 ? bytes : null;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    private string FrozenContentDirectory(string planId) => Path.Combine(_directory, planId + ".frozen");

    internal void SaveWorkerBaseline(string planId, int stepId, int attempt, string machine, IReadOnlyDictionary<string, string> hashes)
    {
        string path = WorkerBaselinePath(planId, stepId, attempt);
        string temporary = path + ".tmp";
        lock (_lock)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(temporary, JsonSerializer.Serialize(new WorkerWorkspaceBaseline(machine,
                new Dictionary<string, string>(hashes, StringComparer.OrdinalIgnoreCase)), SerializerOptions), new UTF8Encoding(false));
            File.Move(temporary, path, overwrite: true);
        }
    }

    internal WorkerWorkspaceBaseline? GetWorkerBaseline(string planId, int stepId, int attempt)
    {
        string path = WorkerBaselinePath(planId, stepId, attempt);
        lock (_lock)
        {
            if (!File.Exists(path)) return null;
            try
            {
                return JsonSerializer.Deserialize<WorkerWorkspaceBaseline>(File.ReadAllText(path), SerializerOptions);
            }
            catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    internal void DeleteWorkerBaseline(string planId, int stepId, int attempt)
    {
        string path = WorkerBaselinePath(planId, stepId, attempt);
        lock (_lock)
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".tmp")) File.Delete(path + ".tmp");
        }
    }

    /// <summary>
    /// Records the test files an accepted tests step froze. A set for the same step replaces the earlier one. A file an earlier set
    /// already froze keeps the content that set accepted: two sets could demand different content for one file, and no restore
    /// could satisfy both.
    /// </summary>
    public PlanRecord? AddFrozenTests(string id, PlanFrozenTestSet set) =>
        Update(id, current =>
        {
            List<PlanFrozenTestSet> others = (current.FrozenTests ?? []).Where(existing => existing.StepId != set.StepId).ToList();
            HashSet<string> frozenBefore = others.SelectMany(existing => existing.Files.Select(file => file.Path)).ToHashSet(StringComparer.Ordinal);
            PlanFrozenTestSet kept = set with { Files = set.Files.Where(file => !frozenBefore.Contains(file.Path)).ToList() };
            return current with { FrozenTests = others.Append(kept).ToList() };
        });

    /// <summary>
    /// Replaces the hash of one frozen test file in one step's set, after a ruling corrected it. Returns the hash it had, or null
    /// when the plan has no such set or the set has no such file (then nothing changes).
    /// </summary>
    public string? AmendFrozenFile(string id, int stepId, string path, string newSha256)
    {
        // Looked up first, so an amendment that matches nothing leaves the saved plan (and its update time) as it is.
        PlanFrozenTestFile? found = Get(id)?.FrozenTests?.FirstOrDefault(set => set.StepId == stepId)?.Files
            .FirstOrDefault(file => string.Equals(file.Path, path, StringComparison.Ordinal));
        if (found is null)
        {
            return null;
        }

        Update(id, current =>
        {
            PlanFrozenTestSet set = current.FrozenTests!.First(candidate => candidate.StepId == stepId);
            PlanFrozenTestSet amended = set with
            {
                Files = set.Files.Select(file => string.Equals(file.Path, path, StringComparison.Ordinal) ? file with { Sha256 = newSha256 } : file).ToList()
            };
            return current with
            {
                FrozenTests = current.FrozenTests!.Select(candidate => candidate.StepId == stepId ? amended : candidate).ToList()
            };
        });
        return found.Sha256;
    }

    private PlanRecord? TryRead(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<PlanRecord>(File.ReadAllText(path), SerializerOptions);
        }
        catch (Exception exception) when (exception is JsonException or IOException)
        {
            return null;
        }
    }

    private void Save(PlanRecord plan)
    {
        string path = PathFor(plan.Id);
        string temp = path + ".tmp";
        byte[] json = System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(plan, SerializerOptions));

        // The plan file is what a restart resumes from, so it must never be half written: written to a temporary file,
        // flushed to the disk (a power cut then cannot leave an empty file behind the rename), then swapped in. A
        // virus scanner holding the file for a moment is waited out rather than stopping a plan in the night.
        for (int tries = 1; ; tries++)
        {
            try
            {
                using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    stream.Write(json);
                    stream.Flush(flushToDisk: true);
                }

                File.Move(temp, path, overwrite: true);
                break;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException && tries < 5)
            {
                Thread.Sleep(200 * tries);
            }
        }

        WriteReadableCopies(plan);
    }

    // A readable copy next to the data, so a run left going overnight can be read with any text
    // viewer. Best effort: the JSON is the record, this is for people.
    private void WriteReadableCopies(PlanRecord plan)
    {
        try
        {
            File.WriteAllText(Path.Combine(_directory, plan.Id + ".md"), ToMarkdown(plan));
            if (plan.Events is { Count: > 0 })
            {
                File.WriteAllText(Path.Combine(_directory, plan.Id + ".report.md"), ToReportMarkdown(plan));
            }
        }
        catch (IOException)
        {
        }
    }

    private static string ExportToProject(PlanRecord plan)
    {
        if (string.IsNullOrWhiteSpace(plan.WorkingDirectory))
        {
            throw new PlanExportException("This plan has no project folder, so it cannot be exported there.");
        }

        try
        {
            string root = Path.GetFullPath(plan.WorkingDirectory);
            string target = PrepareExportTarget(plan, root);
            WriteExportFile(plan, target);
            return target;
        }
        catch (PlanExportException)
        {
            throw;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new PlanExportException($"Could not export the plan into its project folder: {exception.Message}");
        }
    }

    // Creates the export folders and returns the target file, after refusing any target that is unsafe to write.
    private static string PrepareExportTarget(PlanRecord plan, string root)
    {
        if (!Directory.Exists(root))
        {
            throw new PlanExportException($"The project folder does not exist: {root}");
        }

        string plansDirectory = EnsureExportPlansDirectory(root);
        string target = Path.GetFullPath(Path.Combine(plansDirectory, plan.Id + ".md"));
        RefuseTargetOutsideProject(root, target);
        RefuseLinkOrFolderTarget(target);
        RefuseForeignFile(plan, target);
        return target;
    }

    private static string EnsureExportPlansDirectory(string root)
    {
        string metadataDirectory = Path.Combine(root, ".agent-fleet");
        EnsureExportDirectory(metadataDirectory);
        string plansDirectory = Path.Combine(metadataDirectory, "plans");
        EnsureExportDirectory(plansDirectory);
        return plansDirectory;
    }

    private static void RefuseTargetOutsideProject(string root, string target)
    {
        string rootPrefix = root.EndsWith(Path.DirectorySeparatorChar) || root.EndsWith(Path.AltDirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;
        StringComparison pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (!target.StartsWith(rootPrefix, pathComparison))
        {
            throw new PlanExportException("The export path would leave the project folder.");
        }
    }

    private static void RefuseLinkOrFolderTarget(string target)
    {
        if (IsLinkOrReparsePoint(target))
        {
            throw new PlanExportException("The existing plan export path is a link; refusing to overwrite it.");
        }

        if (Directory.Exists(target))
        {
            throw new PlanExportException($"A directory already exists at the plan export path: {target}");
        }
    }

    // An existing export is replaced only when it carries this plan's marker, so a file someone else wrote is never overwritten.
    private static void RefuseForeignFile(PlanRecord plan, string target)
    {
        if (File.Exists(target) && !File.ReadAllText(target).Contains(Marker(plan.Id), StringComparison.Ordinal))
        {
            throw new PlanExportException($"A file already exists at the plan export path: {target}");
        }
    }

    // Writes through a temporary file in the same folder, then swaps it in, so a failed write never leaves a half-written export.
    private static void WriteExportFile(PlanRecord plan, string target)
    {
        string temporary = Path.Combine(Path.GetDirectoryName(target)!, $".{plan.Id}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temporary, ToMarkdown(plan with { ExportedPlanPath = target }), new UTF8Encoding(false));
            File.Move(temporary, target, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    private static void EnsureExportDirectory(string path)
    {
        if (IsLinkOrReparsePoint(path))
        {
            throw new PlanExportException($"The export folder is a link; refusing to write through it: {path}");
        }

        if (!Directory.Exists(path))
        {
            Directory.CreateDirectory(path);
        }

        if (IsLinkOrReparsePoint(path))
        {
            throw new PlanExportException($"The export folder is a link; refusing to write through it: {path}");
        }
    }

    private static bool IsLinkOrReparsePoint(string path)
    {
        try
        {
            if (new DirectoryInfo(path).LinkTarget is not null || new FileInfo(path).LinkTarget is not null)
            {
                return true;
            }

            return (Directory.Exists(path) || File.Exists(path)) &&
                   (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // If link status cannot be checked, fail closed for this optional write.
            return true;
        }
    }

    private string WorkerBaselinePath(string planId, int stepId, int attempt)
    {
        if (!IsValidId(planId) || stepId < 1 || attempt < 1) throw new ArgumentException("Invalid worker baseline identity.");
        return Path.Combine(WorkerBaselinesDirectory, planId, $"{stepId}-{attempt}.baseline");
    }

    private string PathFor(string id) => Path.Combine(_directory, id + ".json");

    [GeneratedRegex("^[0-9a-f]{32}$")]
    private static partial Regex PlanIdPattern();

    [GeneratedRegex(@"\[plan:(?<id>[0-9a-f]{32})\]")]
    private static partial Regex MarkerPattern();
}
