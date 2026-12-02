namespace AgentFleet;

/// <summary>Keeps the hashes of the test files a plan's accepted tests steps froze, so a later step cannot silently change them.</summary>
internal sealed partial class FleetPlanStore
{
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
}
