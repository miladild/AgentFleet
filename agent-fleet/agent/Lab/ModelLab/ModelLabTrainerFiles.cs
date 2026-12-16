namespace AgentFleet;

/// <summary>
/// Finds the trainer scripts: train.py, setup.sh and runtime.json in scripts/model-lab. A published backend carries its own
/// copy beside it (the publish output includes the folder); a dev run has none, so the saved source checkout supplies them.
/// </summary>
internal static class ModelLabTrainerFiles
{
    /// <summary>The trainer folder, relative to the app folder or to the source checkout.</summary>
    public const string FolderRelativePath = "scripts/model-lab";

    /// <summary>The training runner that runs inside WSL.</summary>
    public const string TrainerFile = "train.py";

    /// <summary>The manifest of the default pins: the Unsloth, unsloth_zoo and llama.cpp versions a new environment is built from.</summary>
    public const string ManifestFile = "runtime.json";

    /// <summary>
    /// The trainer folder to use: the app folder's copy when it holds train.py, else the source checkout's when that does, else null.
    /// </summary>
    /// <param name="appFolder">The folder the backend runs from.</param>
    /// <param name="sourceDir">The saved source checkout, or null when none is saved.</param>
    public static string? Resolve(string appFolder, string? sourceDir)
    {
        string bundled = FolderIn(appFolder);
        if (File.Exists(Path.Combine(bundled, TrainerFile)))
        {
            return bundled;
        }

        if (sourceDir is not null)
        {
            string source = FolderIn(sourceDir);
            if (File.Exists(Path.Combine(source, TrainerFile)))
            {
                return source;
            }
        }

        return null;
    }

    private static string FolderIn(string root) => Path.Combine(root, FolderRelativePath.Replace('/', Path.DirectorySeparatorChar));
}
