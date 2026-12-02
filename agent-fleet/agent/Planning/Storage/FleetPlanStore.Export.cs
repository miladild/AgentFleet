using System.Text;

namespace AgentFleet;

/// <summary>Writes a plan's markdown export into the plan's project folder, under the folder's agent-fleet plans directory.</summary>
internal sealed partial class FleetPlanStore
{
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
        catch (Exception exception) when (FileErrors.IsExpectedOrArgument(exception))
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
        if (File.Exists(target) && !File.ReadAllText(target).Contains(PlanMarker.Marker(plan.Id), StringComparison.Ordinal))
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
            File.WriteAllText(temporary, PlanDocuments.ToMarkdown(plan with { ExportedPlanPath = target }), new UTF8Encoding(false));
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
        catch (Exception exception) when (FileErrors.IsExpected(exception))
        {
            // If link status cannot be checked, fail closed for this optional write.
            return true;
        }
    }
}
