using System.Globalization;

namespace AgentFleet;

/// <summary>
/// The switches and limits of the repair-loop hardening, so a run can be compared with and without each part. Every behaviour
/// sits behind one toggle, on unless a setting turns it off, and the options a run used are written to its run log at the start.
/// A setting is read from the environment as FLEET_HARNESS_ followed by the name in capitals with underscores, for example
/// FLEET_HARNESS_ENABLE_FILE_GUARD=false or FLEET_HARNESS_MAX_CALLS_REPAIR=12. A setting with no matching option is ignored.
/// </summary>
internal sealed record HarnessOptions(
    bool EnableFileGuard = true,
    bool EnableContextPacket = true,
    bool EnableRevertNotes = true,
    bool EnableBudgetFilter = true,
    bool EnableArbiter = true,
    int MaxCallsRepair = 10,
    int NudgeAfterReads = 4,
    int EndAfterReads = 6,
    int MaxPacketTokens = 24000,
    int UntouchedSendBacks = 2,
    int ArbiterAfterRounds = 2,
    bool EnableWebLookup = true,
    int WebLookupAfterFailures = 2,
    bool EnableNewPrintCheck = true,
    bool StuckGuardEnabled = true,
    int StuckNoteAfter = 2,
    int StuckStopAfter = 3,
    int StuckUnchargedRoundsPerAttempt = 3,
    bool EnablePrepareDependencies = true,
    bool EnableFileRewrite = true,
    int RewriteRounds = 6)
{
    private const string Prefix = "FLEET_HARNESS_";

    /// <summary>The options from the environment or configuration. A missing or unreadable value keeps its default.</summary>
    public static HarnessOptions FromSettings(Func<string, string?> setting)
    {
        var defaults = new HarnessOptions();
        int stuckNoteAfter = Number(setting, "STUCK_NOTE_AFTER", defaults.StuckNoteAfter, 1, 10);

        return new HarnessOptions(
            Flag(setting, "ENABLE_FILE_GUARD", defaults.EnableFileGuard),
            Flag(setting, "ENABLE_CONTEXT_PACKET", defaults.EnableContextPacket),
            Flag(setting, "ENABLE_REVERT_NOTES", defaults.EnableRevertNotes),
            Flag(setting, "ENABLE_BUDGET_FILTER", defaults.EnableBudgetFilter),
            Flag(setting, "ENABLE_ARBITER", defaults.EnableArbiter),
            Number(setting, "MAX_CALLS_REPAIR", defaults.MaxCallsRepair, 1, 200),
            Number(setting, "NUDGE_AFTER_READS", defaults.NudgeAfterReads, 1, 100),
            Number(setting, "END_AFTER_READS", defaults.EndAfterReads, 1, 100),
            Number(setting, "MAX_PACKET_TOKENS", defaults.MaxPacketTokens, 1000, 200000),
            Number(setting, "UNTOUCHED_SEND_BACKS", defaults.UntouchedSendBacks, 1, 50),
            Number(setting, "ARBITER_AFTER_ROUNDS", defaults.ArbiterAfterRounds, 1, 50),
            Flag(setting, "ENABLE_WEB_LOOKUP", defaults.EnableWebLookup),
            Number(setting, "WEB_LOOKUP_AFTER_FAILURES", defaults.WebLookupAfterFailures, 1, 50),
            Flag(setting, "ENABLE_NEW_PRINT_CHECK", defaults.EnableNewPrintCheck),
            Flag(setting, "STUCK_GUARD_ENABLED", defaults.StuckGuardEnabled),
            stuckNoteAfter,
            // A stop below the note would never be reached after it: it is raised to the note's setting.
            Math.Max(stuckNoteAfter, Number(setting, "STUCK_STOP_AFTER", defaults.StuckStopAfter, 2, 20)),
            Number(setting, "STUCK_UNCHARGED_ROUNDS_PER_ATTEMPT", defaults.StuckUnchargedRoundsPerAttempt, 0, 10),
            Flag(setting, "ENABLE_PREPARE_DEPENDENCIES", defaults.EnablePrepareDependencies),
            Flag(setting, "ENABLE_FILE_REWRITE", defaults.EnableFileRewrite),
            Number(setting, "REWRITE_ROUNDS", defaults.RewriteRounds, 1, 20));
    }

    private static bool Flag(Func<string, string?> setting, string name, bool fallback) =>
        bool.TryParse(setting(Prefix + name), out bool value) ? value : fallback;

    private static int Number(Func<string, string?> setting, string name, int fallback, int minimum, int maximum) =>
        int.TryParse(setting(Prefix + name), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) && value >= minimum && value <= maximum ? value : fallback;

    /// <summary>One line for the run log: every option and its value.</summary>
    public string Describe() =>
        string.Join(", ", new (string Name, object Value)[]
        {
            (nameof(EnableFileGuard), EnableFileGuard), (nameof(EnableContextPacket), EnableContextPacket),
            (nameof(EnableRevertNotes), EnableRevertNotes), (nameof(EnableBudgetFilter), EnableBudgetFilter), (nameof(EnableArbiter), EnableArbiter),
            (nameof(MaxCallsRepair), MaxCallsRepair), (nameof(NudgeAfterReads), NudgeAfterReads), (nameof(EndAfterReads), EndAfterReads),
            (nameof(MaxPacketTokens), MaxPacketTokens),
            (nameof(UntouchedSendBacks), UntouchedSendBacks), (nameof(ArbiterAfterRounds), ArbiterAfterRounds),
            (nameof(EnableWebLookup), EnableWebLookup), (nameof(WebLookupAfterFailures), WebLookupAfterFailures),
            (nameof(EnableNewPrintCheck), EnableNewPrintCheck),
            (nameof(StuckGuardEnabled), StuckGuardEnabled), (nameof(StuckNoteAfter), StuckNoteAfter), (nameof(StuckStopAfter), StuckStopAfter),
            (nameof(StuckUnchargedRoundsPerAttempt), StuckUnchargedRoundsPerAttempt),
            (nameof(EnablePrepareDependencies), EnablePrepareDependencies),
            (nameof(EnableFileRewrite), EnableFileRewrite), (nameof(RewriteRounds), RewriteRounds)
        }.Select(option => $"{option.Name}={(option.Value is bool flag ? (flag ? "on" : "off") : option.Value)}"));
}
