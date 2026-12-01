namespace AgentFleet;

// Turning the step input a model sent into stored steps, and cleaning and shortening its values.
internal sealed partial class FleetPlanStore
{
    private static PlanStep ToStep(PlanStepInput input, int id)
    {
        if (string.IsNullOrWhiteSpace(input.Title))
        {
            throw new ArgumentException($"Step {id} needs a title.");
        }

        // The light tier is for trivial edits. A step that names several files is not one, and a small model measured on a
        // five-file step used up its whole attempt and left code that did not compile.
        IReadOnlyList<string> files = Clean(input.Files);
        string requestedTier = RequestedTier(input.Tier);
        bool tooLargeForLight = requestedTier == FleetTiers.Light && files.Count > MaxLightStepFiles;
        string tier = tooLargeForLight ? FleetTiers.Standard : requestedTier;
        string? note = tooLargeForLight
            ? $"Raised from the light tier to standard: it names {files.Count} files, and the light tier is for trivial edits (at most {MaxLightStepFiles})."
            : null;

        return new PlanStep(
            id,
            input.Title.Trim(),
            input.Detail?.Trim() ?? string.Empty,
            files,
            string.IsNullOrWhiteSpace(input.Verify) ? null : input.Verify.Trim(),
            tier,
            StepStatus.Pending,
            note,
            0,
            null,
            null,
            CleanParallelGroup(input.ParallelGroup),
            RetrySafe: input.RetrySafe,
            DependsOn: input.DependsOn is { Length: > 0 } declared ? declared.Where(id => id > 0).Distinct().Order().ToList() : null,
            AutoRetries: input.Retries is { } retries ? Math.Clamp(retries, 0, PlanAutoRetry.Max) : null,
            Rescue: NormalizeRecoveryScope(input.Rescue),
            Review: PlanSecondOpinion.Normalize(input.Review),
            Kind: string.IsNullOrWhiteSpace(input.Kind) ? null : input.Kind.Trim());
    }

    // The tier a step asks for, trimmed and in lower case; the standard tier when it names none, or one the fleet does not know.
    private static string RequestedTier(string? requested)
    {
        string tier = string.IsNullOrWhiteSpace(requested) ? FleetTiers.Standard : requested.Trim().ToLowerInvariant();
        return Tiers.Contains(tier) ? tier : FleetTiers.Standard;
    }

    internal static string? NormalizeRecoveryScope(string? scope) =>
        scope?.Trim().ToLowerInvariant() switch
        {
            PlanRecoveryScope.WorkerOnly => PlanRecoveryScope.WorkerOnly,
            PlanRecoveryScope.AllowHubRescue => PlanRecoveryScope.AllowHubRescue,
            _ => null
        };

    internal static string? NormalizeHealChecks(string? mode) =>
        mode?.Trim().ToLowerInvariant() switch
        {
            PlanHealChecks.Auto => PlanHealChecks.Auto,
            PlanHealChecks.Ask => PlanHealChecks.Ask,
            _ => null
        };

    // A check is one command; a model's rewrite of it that runs to pages is not a check.
    private static string? Shorten(string? text) =>
        text is null ? null : text.Length <= 600 ? text : text[..600] + "...";

    private static string? CleanParallelGroup(string? group)
    {
        if (string.IsNullOrWhiteSpace(group))
        {
            return null;
        }

        string value = group.Trim().ToLowerInvariant();
        bool validCharacters = value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');
        return value.Length <= 24 && char.IsAsciiLetterOrDigit(value[0]) && validCharacters ? value : null;
    }

    private static List<string> Clean(IEnumerable<string>? items) =>
        (items ?? []).Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).ToList();
}
