namespace AgentFleet;

/// <summary>
/// Which chat tool calls wait for the user before running. Plan runs are never asked.
/// </summary>
/// <param name="Enabled">Older on/off form of Mode: true means all, false means off. Null when not stated. Mode wins when both are set.</param>
/// <param name="TimeoutSeconds">
/// How long a call waits for an answer before it is refused. Kept between 30 and 280 seconds: the web proxy drops a
/// stream that stays silent for 300 seconds, and the chat is silent while a call waits.
/// </param>
/// <param name="Mode">The approval level: off, risky (asks before command, git and HTTP tools) or all (asks before every chat tool call). Null when not stated.</param>
internal sealed record FleetChatApprovalConfig(bool? Enabled = null, int TimeoutSeconds = 240, string? Mode = null)
{
    /// <summary>The shortest wait a chat approval may allow, in seconds.</summary>
    public const int MinTimeoutSeconds = 30;

    /// <summary>The longest wait a chat approval may allow, in seconds.</summary>
    public const int MaxTimeoutSeconds = 280;

    /// <summary>The validation message shown when a configured approval level is not one of the known names.</summary>
    public const string InvalidModeMessage = "chatApprovals.mode must be off, risky or all.";

    // Level names are read without regard to case, so a file edited by hand with "Risky" means risky.
    /// <summary>True when the level is missing or one of off, risky or all, ignoring case.</summary>
    /// <param name="mode">The level name as written in the config, or null.</param>
    public static bool IsValidMode(string? mode) => mode is null || mode.ToLowerInvariant() is "off" or "risky" or "all";

    // A block with neither mode nor enabled uses the default level (risky). Unknown values must never silently weaken
    // approval requirements.
    /// <summary>
    /// Returns the effective settings: the level in lower case (an unknown level becomes all, the strictest), the
    /// Enabled flag derived from it, and the timeout clamped to the allowed range.
    /// </summary>
    public FleetChatApprovalConfig Resolved()
    {
        string level = Mode is not null
            ? IsValidMode(Mode) ? Mode.ToLowerInvariant() : "all"
            : Enabled is null ? "risky" : Enabled.Value ? "all" : "off";
        return this with { Mode = level, Enabled = level != "off", TimeoutSeconds = ClampTimeout(TimeoutSeconds) };
    }

    /// <summary>Limits a timeout to the range from MinTimeoutSeconds to MaxTimeoutSeconds.</summary>
    /// <param name="seconds">The requested wait in seconds.</param>
    public static int ClampTimeout(int seconds) => Math.Clamp(seconds, MinTimeoutSeconds, MaxTimeoutSeconds);
}
