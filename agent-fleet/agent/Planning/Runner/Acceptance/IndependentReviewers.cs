using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// Chooses the independent model that reviews a step's work, and reads the files that model is shown: a model that did not
/// write the code.
/// </summary>
internal sealed partial class IndependentReviewers(PlanRunnerServices services)
{
    private readonly PlanRunnerServices _services = services;

    /// <summary>
    /// The files the step changed in any of its rounds (the ones it names first), then the unchanged files it names, as the hub
    /// holds them now. A file that the step should have changed and did not is where a requirement goes missing. Test files are
    /// left out, unless there is nothing else.
    /// </summary>
    /// <param name="plan">The plan as it is now.</param>
    /// <param name="step">The step under review.</param>
    /// <param name="changedFiles">The files the last round changed.</param>
    /// <param name="atStart">The text of the step's files when it started, by full path; null when it is not known.</param>
    /// <param name="testsOnly">Shows the test files and no other: the review of a tests step.</param>
    internal static List<ReviewFile> ReadFilesToReview(PlanRecord plan, PlanStep step, IReadOnlyList<string> changedFiles,
        IReadOnlyDictionary<string, string>? atStart = null, bool testsOnly = false)
    {
        var files = new List<ReviewFile>();
        if (string.IsNullOrWhiteSpace(plan.WorkingDirectory))
        {
            return files;
        }

        string root = Path.GetFullPath(plan.WorkingDirectory);
        foreach (string relative in FilesToShow(plan, step, changedFiles, root, testsOnly))
        {
            if (ReadReviewText(root, relative) is { } content)
            {
                files.Add(new ReviewFile(relative, content, atStart?.GetValueOrDefault(Path.GetFullPath(Path.Combine(root, relative)))));
            }
        }

        return files;
    }

    // The relative paths to show, the step's own files first, up to the review's file limit.
    private static List<string> FilesToShow(PlanRecord plan, PlanStep step, IReadOnlyList<string> changedFiles, string root, bool testsOnly)
    {
        var paths = new List<string>();
        void Add(string relative)
        {
            string normalized = relative.Replace('\\', '/').TrimStart('/');
            if (normalized.Length > 0 && !paths.Contains(normalized, StringComparer.OrdinalIgnoreCase))
            {
                paths.Add(normalized);
            }
        }

        foreach (string file in StepFileRules.MeaningfulFiles(plan, step, changedFiles)) Add(file);
        foreach (PlanRunEvent runEvent in (plan.Events ?? []).Where(e => e.StepId == step.Id && e.Kind == RunEventKind.RoundClassified))
        {
            foreach (string file in StepFileRules.MeaningfulFiles(plan, step, runEvent.ChangedFiles ?? [])) Add(file);
        }

        string[] changed = [.. paths.OrderByDescending(path =>
            step.Files.Any(named => string.Equals(named.Replace('\\', '/').TrimStart('/'), path, StringComparison.OrdinalIgnoreCase)))];
        IEnumerable<string> inText = NamedFile().Matches(step.Detail ?? string.Empty).Select(name => name.Value);
        foreach (string named in step.Files.Concat(inText).Where(file => IsPlainFile(root, file))) Add(named);
        string[] shown = [.. changed.Concat(paths.Skip(changed.Length))];

        if (testsOnly)
        {
            return [.. shown.Where(TestPaths.IsTestPath).Take(StepReview.MaxFiles)];
        }

        // The code is what is reviewed. The tests take room, and draw the reviewer to things that the step may not change.
        string[] code = [.. shown.Where(path => !TestPaths.IsTestPath(path))];
        return [.. (code.Length > 0 ? code : shown).Take(StepReview.MaxFiles)];
    }

    // Files with settings such as keys are not shown for being named.
    private static bool IsPlainFile(string root, string file) =>
        !file.Contains('*', StringComparison.Ordinal) && !Path.GetFileName(file).StartsWith(".env", StringComparison.OrdinalIgnoreCase) &&
        File.Exists(Path.Combine(root, file.TrimStart('/', '\\')));

    // A file name in the step's text, such as src/app.ts or .gitignore; the full stop that ends a sentence is not part of it.
    [GeneratedRegex(@"(?<![\w./\\-])(?:[\w-]+[/\\]|\.[\w-]+[/\\])*[\w-]*\.[\w.-]*\w")]
    private static partial Regex NamedFile();

    // The text of one file to show; null when the file is missing, linked, outside the project, unreadable or binary.
    private static string? ReadReviewText(string root, string relative)
    {
        string full = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(full) || LinkedPaths.HasLinkedPathComponent(root, full))
        {
            return null;
        }

        string content;
        try
        {
            content = File.ReadAllText(full);
        }
        catch (Exception exception) when (FileErrors.IsExpected(exception))
        {
            return null;
        }

        return content.Contains('\0', StringComparison.Ordinal) ? null : content;
    }

    /// <summary>
    /// Picks a model that did not write the code: the hub when the plan lets it be used and it did not do the work itself, else a
    /// machine other than the author's: one of the standard tier first, then the one with the larger context window, which sees more of the work.
    /// A machine whose last health check failed is passed over, since asking it would only
    /// wait out its connect timeout; when every candidate is passed over, the reason says so. Without a candidate the step is
    /// accepted on its check, and the log says why. New tests are read by the hub in Conservative mode too, when it writes the heavy
    /// steps there (plan.heavyStepsOnHub): a small model does not see that two tests contradict each other.
    /// </summary>
    internal (string Tier, string? Machine, string? Unavailable) ChooseReviewer(PlanRecord plan, PlanStep step, ModelAttemptResult model, bool isTests = false)
    {
        FleetNodeDefinition[] nodes = _services.Fleet?.Nodes.Where(node => !node.Vision).ToArray() ?? [];
        string? hub = nodes.SingleOrDefault(node => node.Fallback)?.Name;
        string? author = model.ModelNode ?? model.Machine;
        bool Same(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
        // Only the last snapshot is read, without a probe: a machine nobody has checked yet is taken to be usable.
        bool NotReady(string name) =>
            _services.Health is not null && _services.Health.TryGetCachedNode(name, out NodeHealthSnapshot? snapshot) && !snapshot.Ready;
        bool passedOver = false;

        if (hub is not null && (_services.AllowsHubRescue(plan, step) || (isTests && _services.HubReadsTests(plan, step))) && !Same(author, hub))
        {
            if (!NotReady(hub))
            {
                return (FleetTiers.Heavy, hub, null);
            }

            passedOver = true;
        }

        FleetNodeDefinition[] others = [.. nodes.Where(node => !Same(node.Name, author) && !Same(node.Name, hub))];
        FleetNodeDefinition? other = others
            .Where(node => !NotReady(node.Name))
            .OrderBy(node => string.Equals(node.Tier, FleetTiers.Standard, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenByDescending(node => node.ContextLength ?? 0)
            .FirstOrDefault();
        if (other is not null)
        {
            return (other.Tier ?? FleetTiers.Standard, other.Name, null);
        }

        // Nothing is left among the others, so each of them was passed over for not being ready.
        passedOver |= others.Length > 0;
        return (FleetTiers.Standard, null, passedOver
            ? "the other machines are not ready"
            : "no machine other than the one that wrote the code may be used");
    }
}
