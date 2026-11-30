using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace AgentFleet;

/// <summary>
/// The commands that update Ollama on a Linux machine, as text. Every value put into a command has been checked against a
/// strict pattern first (a plain version, 64 hex digits, a plain folder name), so nothing in a command can come from a request.
/// The files go in a private folder of the update account, so the sudo rules can name the exact file.
/// </summary>
internal static partial class OllamaLinuxUpdate
{
    public const string CheckSudo = "sudo -n true";
    public const string CheckCurl = "command -v curl";
    public const string CheckZstd = "command -v zstd";
    public const string ReadHome = "printf '%s' \"$HOME\"";

    // Positions in the list Commands returns.
    public const int MakeFolder = 0;
    public const int Download = 1;
    public const int Verify = 2;
    public const int Stop = 3;
    public const int RemoveOld = 4;
    public const int Extract = 5;
    public const int Start = 6;

    private const string FolderName = ".ollama-update";

    [GeneratedRegex(@"^/[A-Za-z0-9._/-]{1,200}\z")]
    private static partial Regex HomePattern();

    /// <summary>The update account's private folder under its home, when the home is a plain path.</summary>
    public static bool TryWorkFolder(string home, out string folder)
    {
        folder = string.Empty;
        string trimmed = home.Trim();
        if (!HomePattern().IsMatch(trimmed) || trimmed.Contains("..", StringComparison.Ordinal) || trimmed.Contains("//", StringComparison.Ordinal))
        {
            return false;
        }

        folder = trimmed.TrimEnd('/') + "/" + FolderName;
        return true;
    }

    public static string FilePath(string folder) => $"{folder}/{OllamaUpdateAssets.LinuxAmd64}";

    public static string Remove(string file) => $"rm -f '{file}'";

    /// <summary>The steps, in order, with the positions named above. <paramref name="sha256"/> is 64 hex digits and <paramref name="url"/> a vetted download address.</summary>
    public static string[] Commands(string folder, Uri url, string sha256)
    {
        string file = FilePath(folder);
        return
        [
            $"mkdir -p -m 700 '{folder}'",
            $"curl -fsSL -o '{file}' '{url.AbsoluteUri}'",
            $"echo '{sha256}  {file}' | sha256sum -c -",
            "sudo -n systemctl stop ollama",
            "sudo -n rm -rf /usr/lib/ollama",
            $"sudo -n tar -I zstd -xf '{file}' -C /usr",
            "sudo -n systemctl start ollama"
        ];
    }

    /// <summary>The same steps for a person at a terminal: the download in the current folder, no private folder, plain sudo.</summary>
    public static IReadOnlyList<string> ManualCommands(Uri url, string? sha256)
    {
        string name = OllamaUpdateAssets.LinuxAmd64;
        List<string> commands = [$"curl -fsSL -o {name} {url.AbsoluteUri}"];
        if (sha256 is not null)
        {
            commands.Add($"echo '{sha256}  {name}' | sha256sum -c -");
        }

        commands.AddRange(
        [
            "sudo systemctl stop ollama",
            "sudo rm -rf /usr/lib/ollama",
            $"sudo tar -I zstd -xf {name} -C /usr",
            "sudo systemctl start ollama"
        ]);
        return commands;
    }
}
