using System.Text;
using System.Text.RegularExpressions;
using Renci.SshNet;

namespace AgentFleet;

/// <summary>
/// Builds and quotes the shell commands run on a worker, for a Linux or a Windows account, and formats what they print.
/// </summary>
internal static class WorkerShellCommands
{
    // The newest part of what a killed command printed is kept: a failing assertion is printed last, before the process hangs.
    private const int MaxPartialOutputCharacters = 20_000;

    // Printed when a command's temp folder cannot be made; quoted the same way for PowerShell and sh.
    private const string TempFolderFailure = "'The command was not run: its temp folder could not be created.'";

    /// <summary>
    /// Joins what a killed command printed to stdout and stderr, keeping only the newest characters. Returns null when nothing was printed.
    /// </summary>
    internal static string? PartialOutputText(string? stdout, string? stderr)
    {
        var text = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(stdout)) text.Append(stdout);
        if (!string.IsNullOrWhiteSpace(stderr))
        {
            if (text.Length > 0) text.Append('\n');
            text.Append("--- stderr ---\n").Append(stderr);
        }

        if (text.Length == 0) return null;
        string kept = text.Length <= MaxPartialOutputCharacters
            ? text.ToString()
            : text.ToString(text.Length - MaxPartialOutputCharacters, MaxPartialOutputCharacters);
        return char.IsLowSurrogate(kept[0]) ? kept[1..] : kept;
    }

    /// <summary>The exit code and both output streams of a finished command, as one text.</summary>
    internal static string CommandOutputText(SshCommand command)
    {
        string output = $"Exit code: {command.ExitStatus}\n--- stdout ---\n{command.Result}";
        if (!string.IsNullOrWhiteSpace(command.Error)) output += $"\n--- stderr ---\n{command.Error}";
        return output;
    }

    /// <summary>
    /// The scratch folder is a sibling of the plan folder, never inside it or equal to it, so a delete can only name the scratch folder.
    /// </summary>
    internal static string ScratchPath(string remoteRoot)
    {
        string root = remoteRoot.TrimEnd('/', '\\');
        if (root.Length == 0) throw new ArgumentException("The worker plan folder has no path.", nameof(remoteRoot));
        return root + "-scratch";
    }

    /// <summary>
    /// The folder the step commands' own temp folders are made in: a sibling of the plan folder like the scratch folder, so a temp
    /// file never shows up as a changed project file.
    /// </summary>
    internal static string TempRootPath(string remoteRoot)
    {
        string root = remoteRoot.TrimEnd('/', '\\');
        if (root.Length == 0) throw new ArgumentException("The worker plan folder has no path.", nameof(remoteRoot));
        return root + "-tmp";
    }

    /// <summary>
    /// Puts in front of a worker command what creates its temp folder and points TEMP, TMP and TMPDIR at it, so a test that
    /// deletes its temp folder deletes only that one and not the account's. When the folder cannot be made the command does not run.
    /// </summary>
    internal static string WithTempFolder(string platform, string tempFolder, string command)
    {
        if (platform == "windows")
        {
            string folder = PowerShellLiteral(WindowsPath(tempFolder));
            return $"try {{ [System.IO.Directory]::CreateDirectory({folder}) | Out-Null }} " +
                $"catch {{ [Console]::Error.WriteLine({TempFolderFailure}); exit 1 }}; " +
                $"$env:TEMP = {folder}; $env:TMP = {folder}; $env:TMPDIR = {folder}; {command}";
        }

        string quoted = QuotePosix(tempFolder);
        return $"mkdir -p -- {quoted} || {{ echo {TempFolderFailure} >&2; exit 1; }}; export TMPDIR={quoted} TEMP={quoted} TMP={quoted}; {command}";
    }

    /// <summary>
    /// Builds the command that replaces the scratch folder with a fresh copy of the plan folder, for a Linux or a Windows worker.
    /// </summary>
    internal static string BuildScratchCopyCommand(string platform, string remoteRoot, string scratch)
    {
        if (platform != "windows")
            return $"rm -rf -- {QuotePosix(scratch)} && cp -a -- {QuotePosix(remoteRoot)} {QuotePosix(scratch)}";
        string source = PowerShellLiteral(WindowsPath(remoteRoot));
        string target = PowerShellLiteral(WindowsPath(scratch));
        return $"if (Test-Path -LiteralPath {target}) {{ Remove-Item -LiteralPath {target} -Recurse -Force }}; " +
            $"New-Item -ItemType Directory -Path {target} | Out-Null; robocopy {source} {target} /E /COPY:DAT /R:1 /W:1; " +
            "if ($LASTEXITCODE -gt 7) { exit $LASTEXITCODE }; exit 0";
    }

    /// <summary>
    /// Builds the command that deletes the scratch folder on a Linux or a Windows worker.
    /// </summary>
    internal static string BuildScratchDeleteCommand(string platform, string scratch) =>
        platform == "windows"
            ? $"Remove-Item -LiteralPath {PowerShellLiteral(WindowsPath(scratch))} -Recurse -Force -ErrorAction SilentlyContinue"
            : $"rm -rf -- {QuotePosix(scratch)}";

    /// <summary>
    /// Quotes a value as a PowerShell single-quoted literal. PowerShell ends such a string at the ASCII quote and at the typographic single
    /// quotes too, so each of them is doubled to stay part of the value.
    /// </summary>
    internal static string PowerShellLiteral(string value)
    {
        var text = new StringBuilder(value.Length + 2).Append('\'');
        foreach (char c in value)
        {
            text.Append(c);
            if (c is '\'' or '‘' or '’' or '‚' or '‛')
            {
                text.Append(c);
            }
        }

        return text.Append('\'').ToString();
    }

    /// <summary>Quotes a value as a POSIX single-quoted literal.</summary>
    internal static string QuotePosix(string value) => "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    private static string QuoteWindows(string value)
    {
        return "\"" + WindowsPath(value).Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    /// <summary>Turns a remote path such as /C:/dir into the Windows form C:\dir.</summary>
    internal static string WindowsPath(string value)
    {
        if (Regex.IsMatch(value, "^/[A-Za-z]:/")) value = value[1..];
        return value.Replace('/', '\\');
    }

    /// <summary>
    /// Builds the command that runs a shell command in a folder on a Windows worker. A command that chains steps with &amp;&amp; or || goes through cmd.exe, the rest through PowerShell.
    /// </summary>
    internal static string BuildWindowsCommand(string directory, string command)
    {
        if (!command.Contains("&&", StringComparison.Ordinal) && !command.Contains("||", StringComparison.Ordinal))
        {
            return BuildPowerShellCommand(directory, command);
        }

        string cmdCommand = $"cd /d {QuoteWindows(directory)} && {command}";
        return $"cmd.exe /d /s /c '{cmdCommand.Replace("'", "''", StringComparison.Ordinal)}'";
    }

    /// <summary>
    /// Builds the command that runs a PowerShell script in a folder on a Windows worker, always through PowerShell: for a script the
    /// fleet writes itself, where a quoted file name holding &amp;&amp; must not send it to cmd.exe.
    /// </summary>
    internal static string BuildPowerShellCommand(string directory, string script) =>
        $"Set-Location -LiteralPath {PowerShellLiteral(WindowsPath(directory))} -ErrorAction Stop; [Environment]::CurrentDirectory = (Get-Location).ProviderPath; {script}";

    /// <summary>The command that runs another command in a folder, for the worker's platform.</summary>
    internal static string InDirectory(string platform, string directory, string command) =>
        platform == "windows" ? BuildWindowsCommand(directory, command) : $"cd {QuotePosix(directory)} && {command}";
}
