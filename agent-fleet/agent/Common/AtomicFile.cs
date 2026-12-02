using System.Text;

namespace AgentFleet;

/// <summary>
/// Options for <see cref="AtomicFile"/> writes. <see cref="Flush"/> forces the bytes to disk before the swap, so a power cut cannot
/// leave an empty file behind the rename. <see cref="Retries"/> waits out a short lock, such as a virus scanner holding the file.
/// </summary>
/// <param name="Flush">Whether to flush the temporary file to disk before it replaces the target.</param>
/// <param name="Retries">How many times a failed write is tried again after a short wait; the wait grows with each attempt.</param>
/// <param name="Encoding">The text encoding for <see cref="AtomicFile.WriteAllText"/>; null means UTF-8 without a byte order mark.</param>
internal sealed record AtomicWrite(bool Flush = false, int Retries = 0, Encoding? Encoding = null);

/// <summary>
/// Writes a whole file so that a reader sees the old file or the new one, never half of one. The bytes go to a temporary file
/// beside the target, which then replaces the target. A failed attempt removes its temporary file.
/// </summary>
internal static class AtomicFile
{
    private static readonly UTF8Encoding DefaultEncoding = new(false);

    /// <summary>Writes <paramref name="text"/> to <paramref name="path"/> atomically, using the encoding in <paramref name="options"/>.</summary>
    /// <param name="path">The file to write.</param>
    /// <param name="text">The text to store.</param>
    /// <param name="options">The write options; null for a plain atomic write.</param>
    internal static void WriteAllText(string path, string text, AtomicWrite? options = null)
    {
        Encoding encoding = options?.Encoding ?? DefaultEncoding;
        WriteAllBytes(path, encoding.GetBytes(text), options);
    }

    /// <summary>Writes <paramref name="bytes"/> to <paramref name="path"/> atomically, creating the folder when it is missing.</summary>
    /// <param name="path">The file to write.</param>
    /// <param name="bytes">The bytes to store.</param>
    /// <param name="options">The write options; null for a plain atomic write.</param>
    internal static void WriteAllBytes(string path, byte[] bytes, AtomicWrite? options = null)
    {
        AtomicWrite write = options ?? new AtomicWrite();
        string temporary = path + ".tmp";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                WriteTemporary(temporary, bytes, write.Flush);
                File.Move(temporary, path, overwrite: true);
                return;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException && attempt <= write.Retries)
            {
                Thread.Sleep(200 * attempt);
            }
            catch
            {
                if (File.Exists(temporary))
                {
                    File.Delete(temporary);
                }

                throw;
            }
        }
    }

    private static void WriteTemporary(string temporary, byte[] bytes, bool flush)
    {
        if (!flush)
        {
            File.WriteAllBytes(temporary, bytes);
            return;
        }

        using FileStream stream = new(temporary, FileMode.Create, FileAccess.Write, FileShare.None);
        stream.Write(bytes);
        stream.Flush(flushToDisk: true);
    }
}
