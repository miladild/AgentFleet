namespace AgentFleet;

/// <summary>
/// Chooses the independent model that reviews a step's work, and reads the files that model is shown. The review of an accepted
/// step and the test rulings both use it, so both pick a model that did not write the code and show it the same files.
/// </summary>
internal sealed class IndependentReviewers(PlanRunnerServices services)
{
    private readonly PlanRunnerServices _services = services;

    // A package manager's lock file or a build cache rewritten as a side effect is not progress on the step.
    internal static IReadOnlyList<string> MeaningfulFiles(PlanRecord plan, PlanStep step, IEnumerable<string> changedFiles) =>
        changedFiles.Where(file => !RepairLadder.IsNotProgress(file) || StepNames(plan, step, file)).ToArray();

    internal static bool StepNames(PlanRecord plan, PlanStep step, string relative)
    {
        if (string.IsNullOrWhiteSpace(plan.WorkingDirectory))
        {
            return false;
        }

        string full = Path.GetFullPath(Path.Combine(plan.WorkingDirectory, relative.Replace('/', Path.DirectorySeparatorChar)));
        return FleetPlanContext.DeclaredPaths(plan, step).Any(declared => FleetPlanContext.Names(declared, full));
    }

    // The files the step changed in any of its rounds (the ones it names first), as the hub holds them now. Where nothing is
    // known to have changed (git could not tell), the files the step names stand for them.
    internal static List<(string Path, string Content)> ReadFilesToReview(PlanRecord plan, PlanStep step, IReadOnlyList<string> changedFiles)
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

        foreach (string file in MeaningfulFiles(plan, step, changedFiles)) Add(file);
        foreach (PlanRunEvent runEvent in (plan.Events ?? []).Where(e => e.StepId == step.Id && e.Kind == RunEventKind.RoundClassified))
        {
            foreach (string file in MeaningfulFiles(plan, step, runEvent.ChangedFiles ?? [])) Add(file);
        }

        if (paths.Count == 0)
        {
            foreach (string named in step.Files.Where(file => !file.Contains('*', StringComparison.Ordinal) && !file.EndsWith('/'))) Add(named);
        }

        string[] ordered = paths
            .OrderByDescending(path => step.Files.Any(named => string.Equals(named.Replace('\\', '/').TrimStart('/'), path, StringComparison.OrdinalIgnoreCase)))
            .Take(StepReview.MaxFiles)
            .ToArray();

        var files = new List<(string Path, string Content)>();
        if (string.IsNullOrWhiteSpace(plan.WorkingDirectory))
        {
            return files;
        }

        string root = Path.GetFullPath(plan.WorkingDirectory);
        int total = 0;
        foreach (string relative in ordered)
        {
            string full = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(full) || LinkedPaths.HasLinkedPathComponent(root, full))
            {
                continue;
            }

            string content;
            try
            {
                content = File.ReadAllText(full);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            if (content.Contains('\0', StringComparison.Ordinal))
            {
                continue;
            }

            if (content.Length > StepReview.MaxCharactersPerFile)
            {
                content = content[..StepReview.MaxCharactersPerFile] + "\n[the rest of the file is cut; read it with read_file]";
            }

            if (total + content.Length > StepReview.MaxCharactersInTotal && files.Count > 0)
            {
                break;
            }

            total += content.Length;
            files.Add((relative, content));
        }

        return files;
    }

    // A model that did not write the code: the hub when the plan lets it be used and it did not do the work itself, else a
    // machine other than the author's. A machine whose last health check failed is passed over, since asking it would only
    // wait out its connect timeout; when every candidate is passed over, the reason says so. Without a candidate the step is
    // accepted on its check, and the log says why.
    internal (string Tier, string? Machine, string? Unavailable) ChooseReviewer(PlanRecord plan, PlanStep step, ModelAttemptResult model)
    {
        FleetNodeDefinition[] nodes = _services.Fleet?.Nodes.Where(node => !node.Vision).ToArray() ?? [];
        string? hub = nodes.SingleOrDefault(node => node.Fallback)?.Name;
        string? author = model.ModelNode ?? model.Machine;
        bool Same(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
        // Only the last snapshot is read, without a probe: a machine nobody has checked yet is taken to be usable.
        bool NotReady(string name) =>
            _services.Health is not null && _services.Health.TryGetCachedNode(name, out NodeHealthSnapshot? snapshot) && !snapshot.Ready;
        bool passedOver = false;

        if (hub is not null && _services.AllowsHubRescue(plan, step) && !Same(author, hub))
        {
            if (!NotReady(hub))
            {
                return (FleetTiers.Heavy, hub, null);
            }

            passedOver = true;
        }

        FleetNodeDefinition[] others = nodes.Where(node => !Same(node.Name, author) && !Same(node.Name, hub)).ToArray();
        FleetNodeDefinition? other = others
            .Where(node => !NotReady(node.Name))
            .OrderBy(node => string.Equals(node.Tier, FleetTiers.Standard, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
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
