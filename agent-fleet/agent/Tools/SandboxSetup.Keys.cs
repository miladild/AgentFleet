using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>Creates and reads the fleet's SSH key for the sandbox setup.</summary>
internal static partial class SandboxSetup
{
    [GeneratedRegex(@"^ssh-(rsa|ed25519) [A-Za-z0-9+/=]+( [A-Za-z0-9._@-]{1,100})?$")]
    private static partial Regex PublicKeyPattern();

    /// <summary>
    /// Reads the fleet's key without changing anything: whether the private key file exists and, when its public half is
    /// present and well formed, that half too.
    /// </summary>
    public static SshKeyInfo ReadKey(string? path)
    {
        string keyPath = string.IsNullOrWhiteSpace(path) ? DefaultKeyPath() : path.Trim();
        if (!File.Exists(keyPath))
        {
            return new SshKeyInfo(keyPath, false, null);
        }

        string publicPath = keyPath + ".pub";
        string? publicKey = File.Exists(publicPath) ? File.ReadAllText(publicPath).Trim() : null;
        return publicKey is not null && PublicKeyPattern().IsMatch(publicKey)
            ? new SshKeyInfo(keyPath, true, publicKey)
            : new SshKeyInfo(keyPath, true, null, $"There is a key at {keyPath}, but no readable {Path.GetFileName(publicPath)} next to it, so the fleet cannot show or install its public half.");
    }

    /// <summary>Makes a new key pair for the fleet. Never replaces a file that is already there.</summary>
    public static SshKeyInfo CreateKey(string? path)
    {
        string keyPath = string.IsNullOrWhiteSpace(path) ? DefaultKeyPath() : path.Trim();
        if (!Path.IsPathFullyQualified(keyPath))
        {
            throw new ArgumentException("Give the key a full path, for example " + DefaultKeyPath());
        }

        if (File.Exists(keyPath) || File.Exists(keyPath + ".pub"))
        {
            return ReadKey(keyPath);
        }

        string directory = Path.GetDirectoryName(keyPath)!;
        if (!Directory.Exists(directory))
        {
            if (OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(directory);
            }
            else
            {
                Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        using RSA rsa = RSA.Create(3072);
        string privatePem = rsa.ExportRSAPrivateKeyPem();
        WritePrivate(keyPath, privatePem + "\n");

        RSAParameters parameters = rsa.ExportParameters(includePrivateParameters: false);
        using var blob = new MemoryStream();
        WriteSshString(blob, Encoding.ASCII.GetBytes("ssh-rsa"));
        WriteSshString(blob, Mpint(parameters.Exponent!));
        WriteSshString(blob, Mpint(parameters.Modulus!));
        string host = Regex.Replace(Environment.MachineName.ToLowerInvariant(), "[^a-z0-9.-]", "-");
        string publicKey = $"ssh-rsa {Convert.ToBase64String(blob.ToArray())} agent-fleet@{host}";
        File.WriteAllText(keyPath + ".pub", publicKey + "\n");
        return new SshKeyInfo(keyPath, true, publicKey);
    }

    // Only the account the backend runs as may read the private key.
    private static void WritePrivate(string path, string content)
    {
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllText(path, content);
            var security = new System.Security.AccessControl.FileSecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
                System.Security.Principal.WindowsIdentity.GetCurrent().User!,
                System.Security.AccessControl.FileSystemRights.FullControl,
                System.Security.AccessControl.AccessControlType.Allow));
            new FileInfo(path).SetAccessControl(security);
            return;
        }

        using var stream = new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
        });
        stream.Write(Encoding.ASCII.GetBytes(content));
    }

    private static void WriteSshString(Stream stream, byte[] data)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length, (uint)data.Length);
        stream.Write(length);
        stream.Write(data);
    }

    // SSH's mpint: big-endian, no leading zeros, and a zero byte in front when the top bit is set.
    private static byte[] Mpint(byte[] value)
    {
        int start = 0;
        while (start < value.Length - 1 && value[start] == 0)
        {
            start++;
        }

        byte[] trimmed = value[start..];
        return (trimmed[0] & 0x80) != 0 ? [0, .. trimmed] : trimmed;
    }
}
