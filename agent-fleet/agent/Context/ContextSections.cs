using System.Text;

namespace AgentFleet;

/// <summary>
/// Writes each part of an assembled context as a labelled section, and lays the sections out within the
/// character budget. Each Add method adds nothing when its source is empty, so a missing part leaves no heading.
/// </summary>
internal static class ContextSections
{
    /// <summary>Adds the current task line, when there is one, as a required section so it is never cut.</summary>
    public static void AddCurrentTask(List<(string Text, bool Required)> sections, string? currentTask)
    {
        if (!string.IsNullOrWhiteSpace(currentTask))
        {
            sections.Add(($"Current task: {ContextText.Clip(currentTask, 600)}", true));
        }
    }

    /// <summary>
    /// Adds the pinned constraints and decisions as a required section and records their event ids. Each line says
    /// who pinned it, so a note the assistant wrote is never presented as an instruction from the user.
    /// </summary>
    public static void AddPinned(List<(string Text, bool Required)> sections, IReadOnlyList<FleetContextEvent> pinned, List<long> eventIds)
    {
        if (pinned.Count == 0)
        {
            return;
        }

        var text = new StringBuilder();
        text.AppendLine("Pinned constraints and decisions (still in force):");
        foreach (FleetContextEvent e in pinned)
        {
            // Who pinned it matters: a decision the user made is theirs; one the assistant noted was written by a
            // model that may have been reading untrusted text, so it is labelled as such.
            string category = ContextText.String(e.Payload, "category") ?? "decision";
            string by = e.Actor == "user" ? "from the user" : "noted by the assistant";
            text.AppendLine($"- [{category}, {by}] {ContextText.Body(e)}");
            eventIds.Add(e.Id);
        }

        sections.Add((text.ToString().TrimEnd(), true));
    }

    /// <summary>
    /// Adds the handoff from the previous step as a required section. Constraints that repeat a pinned fact are left
    /// out, so the section carries only what is new, and its source event ids are recorded.
    /// </summary>
    public static void AddHandoff(
        List<(string Text, bool Required)> sections,
        FleetHandoffRecord? handoff,
        IReadOnlyList<FleetContextEvent> pinned,
        List<long> eventIds)
    {
        if (handoff is null)
        {
            return;
        }

        HandoffEnvelope h = handoff.Envelope;
        var text = new StringBuilder();
        // No time of day here: this text leads the prompt and is meant to stay identical between calls.
        text.AppendLine($"Handoff from {h.FromAgent ?? "the previous step"}:");
        AppendLine(text, "Goal", h.Goal);
        // Pinned facts are printed above; the handoff repeats them so it stands on its own, and only the rest is new here.
        var pinnedTexts = pinned.Select(e => ContextText.Clip(ContextText.String(e.Payload, "text"), 300)).ToHashSet(StringComparer.Ordinal);
        AppendList(text, "Constraints and assumptions", [.. h.Constraints.Where(item => !pinnedTexts.Contains(item))]);
        AppendLine(text, "Next action", h.NextAction);
        AppendLine(text, "Done when", h.CompletionCondition);
        AppendList(text, "Completed", h.CompletedWork);
        AppendList(text, "Verification evidence", h.VerificationEvidence);
        AppendList(text, "Open questions", h.OpenQuestions);
        AppendList(text, "Risks", h.Risks);
        eventIds.AddRange(h.SourceEventIds);
        sections.Add((text.ToString().TrimEnd(), true));
    }

    /// <summary>Adds the latest visible turns as an optional section, for a conversation continued from another front end.</summary>
    public static void AddTranscript(List<(string Text, bool Required)> sections, IReadOnlyList<(string Role, string Text)> turns)
    {
        if (turns.Count == 0)
        {
            return;
        }

        var text = new StringBuilder();
        text.AppendLine("Latest turns of this conversation (it was continued from another front end, so they are not in your message list):");
        foreach ((string role, string said) in turns)
        {
            text.AppendLine($"- {role}: {said}");
        }

        sections.Add((text.ToString().TrimEnd(), false));
    }

    /// <summary>
    /// Adds the files earlier work recorded, each with its state (missing, changed or unchanged), and records their
    /// ids. A changed or missing file is flagged so the agent reads it again before relying on it.
    /// </summary>
    public static void AddArtifacts(
        List<(string Text, bool Required)> sections,
        IReadOnlyList<FleetArtifact> artifacts,
        List<string> artifactIds)
    {
        if (artifacts.Count == 0)
        {
            return;
        }

        var text = new StringBuilder();
        text.AppendLine("Files earlier work recorded (checked just now against the disk):");
        foreach (FleetArtifact a in artifacts)
        {
            string status = !a.Exists
                ? "MISSING now"
                : a.MatchesRecordedHash
                    ? "unchanged"
                    : "CHANGED since it was recorded, so read it again before relying on it";
            text.AppendLine($"- {a.Path} (version {a.Version}, sha256 {ContextText.ShortHash(a.Sha256)}): {status}");
            artifactIds.Add(a.Id);
        }

        sections.Add((text.ToString().TrimEnd(), false));
    }

    /// <summary>Adds the summary of earlier work as an optional section, when the record has one.</summary>
    public static void AddSummary(List<(string Text, bool Required)> sections, FleetContextSummaryRecord? summary)
    {
        if (summary is not null)
        {
            sections.Add(($"Earlier work, summarised (version {summary.Version}, covers events {summary.StartSequence} to {summary.EndSequence}; the full record is kept):\n{summary.Text}", false));
        }
    }

    /// <summary>Adds the recent checks and errors as an optional section and records their event ids.</summary>
    public static void AddRecent(List<(string Text, bool Required)> sections, IReadOnlyList<FleetContextEvent> recent, List<long> eventIds)
    {
        if (recent.Count == 0)
        {
            return;
        }

        var text = new StringBuilder();
        text.AppendLine("Recent checks and errors:");
        foreach (FleetContextEvent e in recent)
        {
            text.AppendLine($"- {ContextText.Describe(e)}");
            eventIds.Add(e.Id);
        }

        sections.Add((text.ToString().TrimEnd(), false));
    }

    /// <summary>
    /// Lays the sections out in order within the character budget. Required sections always fit; an optional one that
    /// does not fit is cut at the budget when a useful part of it remains, otherwise dropped.
    /// </summary>
    /// <param name="sections">The sections in priority order, each with its text and whether it is required.</param>
    /// <param name="maxCharacters">The character budget for the joined text.</param>
    /// <param name="truncated">Set to true when any section was cut or dropped.</param>
    /// <returns>The joined text, with the trailing whitespace removed.</returns>
    public static string JoinWithinBudget(List<(string Text, bool Required)> sections, int maxCharacters, out bool truncated)
    {
        truncated = false;
        var result = new StringBuilder();
        foreach ((string text, bool required) in sections)
        {
            int room = maxCharacters - result.Length - 2;
            if (required || text.Length <= room)
            {
                result.AppendLine(text).AppendLine();
            }
            else if (room > 300)
            {
                result.AppendLine(text[..room].TrimEnd() + " ...").AppendLine();
                truncated = true;
            }
            else
            {
                truncated = true;
            }
        }

        return result.ToString().TrimEnd();
    }

    private static void AppendLine(StringBuilder text, string label, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            text.AppendLine($"- {label}: {ContextText.Clip(value, 400)}");
        }
    }

    private static void AppendList(StringBuilder text, string label, IReadOnlyList<string> items)
    {
        if (items.Count == 0)
        {
            return;
        }

        text.AppendLine($"- {label}:");
        foreach (string item in items.Take(8))
        {
            text.AppendLine($"  - {ContextText.Clip(item, 300)}");
        }
    }
}
