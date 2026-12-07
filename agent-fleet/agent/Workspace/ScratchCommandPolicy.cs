using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// The shell commands that may not run in a project folder or a worker's scratch copy of it: Git and GitHub, changes to the machine,
/// and anything that reaches outside the project. The plan tool policy and the worker workspace use the same rule.
/// </summary>
internal static partial class ScratchCommandPolicy
{
    [GeneratedRegex(@"(?ix)
        \b(?:git(?:\.exe)?\s+(?:(?:--no-pager|-c\s+\S+|-C\s+\S+)\s+)*(?:add|commit|push|pull|fetch|reset|clean|checkout|restore|rebase|merge|cherry-pick|tag|worktree|stash|switch|revert))\b
        |\b(?:curl|wget|Invoke-WebRequest|Invoke-RestMethod|iwr|irm|ssh|scp|sftp|ftp|nc|netcat|telnet)\b
        |\b(?:npm|pnpm|yarn|bun)\s+(?:run\s+)?(?:publish|deploy|release)\b|\b(?:twine\s+upload|dotnet\s+nuget\s+push|cargo\s+publish)\b
        |\b(?:kubectl|helm|terraform\s+(?:apply|destroy|import)|docker\s+push)\b
        |\b(?:sudo|runas)\b|\bStart-Process\b[^\r\n]*\b-Verb\s+RunAs\b
        |\b(?:rm\s+(?:-[a-z]*r[a-z]*|--recursive)|rmdir\s+/s|rd\s+/s|del\s+/s)\b
        |\bRemove-Item\b[^\r\n]*(?<![\w-])-Recurse\b
        |(?:^|[\s/\\""'=(])\.\.(?=$|[\s/\\""')])")]
    private static partial Regex UnsafeCommand();

    // What a plan step must never do to the machine it runs on: a model that is stuck will try anything that makes its check
    // pass, and measured on a real worker it set the limited account's PowerShell execution policy so that a blocked npm
    // script would run. These change a security setting, a service, an account or the machine's configuration, and they
    // outlive the plan, so they are refused whoever asks and whatever the scope (Process included: it is never needed).
    [GeneratedRegex(@"(?ix)
        \bSet-ExecutionPolicy\b
        |\b(?:Set|Add|Remove)-MpPreference\b|\bDisable-WindowsOptionalFeature\b|\bDisable-NetFirewall(?:Rule|Profile)\b
        |\bnetsh(?:\.exe)?\s+advfirewall\b|\b(?:New|Set|Remove|Enable)-NetFirewall(?:Rule|Profile)\b
        |\breg(?:\.exe)?\s+(?:add|delete|import|load|unload|restore)\b|\bregedit(?:\.exe)?\b
        |\b(?:New|Set|Remove)-ItemProperty\b[^\r\n]*\bHK(?:LM|CU|CR|U|CC)\b[:\\]
        |\bschtasks(?:\.exe)?\s+/(?:create|change|delete)\b|\b(?:Register|Set|Unregister)-ScheduledTask\b
        |\b(?:New|Set|Remove)-Service\b|\bsc(?:\.exe)?\s+(?:create|config|delete|failure)\b
        |\bnet(?:1)?\s+(?:user|localgroup|accounts)\b|\b(?:New|Set|Remove)-LocalUser\b|\b(?:Add|Remove)-LocalGroupMember\b
        |\bsetx(?:\.exe)?\b|\bSetEnvironmentVariable\s*\([^)]*,\s*['""]?(?:User|Machine)\b
        |\b(?:icacls|takeown|cacls)(?:\.exe)?\b|\bSet-Acl\b
        |\b(?:npm|pnpm|yarn|bun)\s+(?:(?!--(?:\s|$))\S+\s+)*(?:-g|--global|--location[= ]global)(?=\s|$)|\byarn\s+global\b|\bnpm\s+config\s+set\b")]
    private static partial Regex MachineChange();

    [GeneratedRegex(@"\b(?:git(?:\.exe)?|gh(?:\.exe)?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex RepositoryCli();

    /// <summary>The reason a shell command may not run during a plan, or null when it may. Git and GitHub commands, machine changes and unsafe paths are refused.</summary>
    public static string? CommandRefusal(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        if (RepositoryCli().IsMatch(command))
        {
            return "Blocked by unattended plan policy: Git and GitHub commands cannot run through the shell. Use the dedicated read-only Git inspection tool when needed; repository writes and remote GitHub actions require a separate user-approved action.";
        }

        if (MachineChange().IsMatch(command))
        {
            return "Blocked by unattended plan policy: this command changes a security setting or the configuration of the machine (execution policy, firewall, Defender, registry, services, scheduled tasks, accounts, permissions, environment, global packages). " +
                   "Plan commands work inside the project only. If the project cannot be built here without such a change, say so in one sentence instead of trying it.";
        }

        if (UnsafeCommand().IsMatch(command))
        {
            return "Blocked by unattended plan policy: this command can affect a remote service, another machine, repository history, or paths outside the project. Keep plan checks and repair commands local to the selected workspace.";
        }

        return null;
    }
}
