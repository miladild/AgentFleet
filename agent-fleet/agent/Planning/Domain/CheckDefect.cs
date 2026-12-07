namespace AgentFleet;

/// <summary>The kinds of defect a check can show. Each one names a way the check, not the work, is at fault.</summary>
internal enum CheckDefectKind
{
    /// <summary>The check runs a program that does not exit on its own, such as a watch mode or a server.</summary>
    NeverFinishes,

    /// <summary>The shell cannot parse the check as written.</summary>
    ShellSyntax,

    /// <summary>The check starts a program that is not installed.</summary>
    ProgramMissing,

    /// <summary>The check names a file that does not exist and that no step creates.</summary>
    FileMissing,

    /// <summary>The check hit its time limit twice with the same output.</summary>
    TimedOut,

    /// <summary>The model reported that the check cannot pass, and its evidence is in the output.</summary>
    ReportedByModel
}

/// <summary>A sign that the check, not the work, is what is wrong. A sign is only a reason to ask the auditor.</summary>
internal sealed record CheckDefect(CheckDefectKind Kind, string Evidence)
{
    /// <summary>The defect in words for the auditor, such as "the check never finishes".</summary>
    public string Name => Kind switch
    {
        CheckDefectKind.NeverFinishes => "the check never finishes",
        CheckDefectKind.ShellSyntax => "the shell cannot run the check as written",
        CheckDefectKind.ProgramMissing => "the check's program is not there",
        CheckDefectKind.FileMissing => "a file the check names is not there",
        CheckDefectKind.TimedOut => "the check timed out twice with the same output",
        _ => "the model reported that the check cannot pass"
    };
}
