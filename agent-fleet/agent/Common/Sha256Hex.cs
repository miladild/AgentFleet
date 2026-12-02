using System.Security.Cryptography;
using System.Text;

namespace AgentFleet;

/// <summary>
/// SHA-256 digests as hex text. Each member names its letter case, because the stored names and comparisons in this
/// code depend on it: an upper-case digest is compared with upper-case names, a lower-case one with lower-case names.
/// The stream overloads hash the stream as it is read, so a large file is never held in memory whole.
/// </summary>
internal static class Sha256Hex
{
    /// <summary>The digest of the bytes as upper-case hex.</summary>
    /// <param name="bytes">The bytes to hash.</param>
    /// <returns>The 64-character upper-case hex digest.</returns>
    internal static string Upper(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    /// <summary>The digest of the UTF-8 encoding of the text as upper-case hex.</summary>
    /// <param name="utf8Text">The text to encode as UTF-8 and hash.</param>
    /// <returns>The 64-character upper-case hex digest.</returns>
    internal static string Upper(string utf8Text) => Upper(Encoding.UTF8.GetBytes(utf8Text));

    /// <summary>The digest of everything the stream yields, read to its end, as upper-case hex.</summary>
    /// <param name="stream">The stream to read to its end and hash.</param>
    /// <returns>The 64-character upper-case hex digest.</returns>
    internal static string Upper(Stream stream) => Convert.ToHexString(SHA256.HashData(stream));

    /// <summary>The digest of the bytes as lower-case hex.</summary>
    /// <param name="bytes">The bytes to hash.</param>
    /// <returns>The 64-character lower-case hex digest.</returns>
    internal static string Lower(ReadOnlySpan<byte> bytes) => Upper(bytes).ToLowerInvariant();

    /// <summary>The digest of the UTF-8 encoding of the text as lower-case hex.</summary>
    /// <param name="utf8Text">The text to encode as UTF-8 and hash.</param>
    /// <returns>The 64-character lower-case hex digest.</returns>
    internal static string Lower(string utf8Text) => Upper(utf8Text).ToLowerInvariant();

    /// <summary>The digest of everything the stream yields, read to its end, as lower-case hex.</summary>
    /// <param name="stream">The stream to read to its end and hash.</param>
    /// <returns>The 64-character lower-case hex digest.</returns>
    internal static string Lower(Stream stream) => Upper(stream).ToLowerInvariant();
}
