namespace AgentFleet.Tests;

// Runs a test body against a scratch folder and deletes the folder afterwards, even when the body fails. The tests use
// these instead of writing their own try/finally, so the cleanup is the same everywhere.
internal static class ScratchProject
{
    // Runs an async body and then deletes the project folder.
    internal static async Task RunAsync(string project, Func<Task> body)
    {
        try
        {
            await body();
        }
        finally
        {
            ScratchPaths.DeleteTree(project);
        }
    }

    // Runs a synchronous body and then deletes the project folder.
    internal static void Run(string project, Action body)
    {
        try
        {
            body();
        }
        finally
        {
            ScratchPaths.DeleteTree(project);
        }
    }

    // Creates a new git project, runs the body with its path, and deletes the project afterwards.
    internal static Task WithGitProjectAsync(Func<string, Task> body)
    {
        string project = NewGitProject();
        return RunAsync(project, () => body(project));
    }

    // A git project committed in its state before the step: src/limit.cs holds the old code and there are no tests yet.
    internal static string NewGitProject()
    {
        string project = NewFolderProject();
        TestGit.Init(project);
        TestGit.CommitAll(project, "start");
        return project;
    }

    // A folder with src/limit.cs holding the old code, not yet a git repository.
    internal static string NewFolderProject()
    {
        string project = ScratchPaths.Unique("fleet-failfirst-run-");
        Directory.CreateDirectory(Path.Combine(project, "src"));
        File.WriteAllText(Path.Combine(project, "src", "limit.cs"), "old code\n");
        return project;
    }
}
