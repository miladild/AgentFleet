namespace AgentFleet;

/// <summary>
/// Moves the environment links (envs/current and envs/previous) inside WSL. A link is replaced by making a new link beside it and
/// renaming it over the old one, so a reader sees either the old target or the new one, never a missing link.
/// </summary>
internal sealed class ModelLabRuntimeLinks(ILabWsl wsl, string distro)
{
    /// <summary>The name of the link to the environment training uses.</summary>
    public const string CurrentName = ModelLabRuntimeProbe.CurrentLink;

    /// <summary>The name of the link to the environment before it.</summary>
    public const string PreviousName = ModelLabRuntimeProbe.PreviousLink;

    /// <summary>Points the link at the target (as a relative link: a version name, or ../venv). The link is replaced atomically.</summary>
    public async Task ReplaceAsync(string linkPath, string target, CancellationToken ct)
    {
        string next = linkPath + ".next";
        await RunAsync(["rm", "-f", "--", next], ct);
        await RunAsync(["ln", "-s", "--", target, next], ct);
        await RunAsync(["mv", "-T", "--", next, linkPath], ct);
    }

    /// <summary>Removes a link. A path that is not there is not an error.</summary>
    public Task RemoveAsync(string linkPath, CancellationToken ct) => RunAsync(["rm", "-f", "--", linkPath], ct);

    /// <summary>The name a link target stands for, such as 2026.12.9, or venv for the legacy venv. Null for no target.</summary>
    public static string? NameOf(string? target) => ModelLabRuntimeProbe.NameOfTarget(target);

    // A command that must succeed. A failed one ends the update with the command named, and nothing it did is hidden.
    private async Task RunAsync(string[] arguments, CancellationToken ct)
    {
        LabWslResult result = await wsl.RunAsync(distro, arguments, ct);
        if (result.ExitCode != 0)
        {
            throw new ModelLabException(ModelLabFailure.Upstream, $"WSL could not run {arguments[0]} to move the environment link (exit code {result.ExitCode}).");
        }
    }
}
