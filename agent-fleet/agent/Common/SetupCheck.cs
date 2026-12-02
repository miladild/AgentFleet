namespace AgentFleet;

/// <summary>
/// A button on a setup check that opens a page or starts the fix the checklist offers.
/// </summary>
internal sealed record SetupAction(string Kind, string Label, string? Url = null, string? Model = null, string? Tab = null);

/// <summary>
/// One line of the setup checklist: what was looked at, how it came out, and what the owner can do about it.
/// </summary>
internal sealed record SetupCheck(
    string Id,
    string Area,
    string Status,
    string Title,
    string Detail,
    string? Fix = null,
    string? Command = null,
    SetupAction? Action = null);

/// <summary>
/// The status words a setup check can carry. The web checklist shows each one with its own colour and icon,
/// so every check that builds one uses the same words.
/// </summary>
internal static class SetupCheckStatus
{
    /// <summary>The check passed.</summary>
    public const string Ok = "ok";

    /// <summary>The check found something the owner should look at.</summary>
    public const string Warn = "warn";

    /// <summary>The check found a problem that needs fixing.</summary>
    public const string Fail = "fail";

    /// <summary>The check reports a fact, such as a feature being switched off, and nothing is wrong.</summary>
    public const string Info = "info";
}
