using System.Text;

namespace AgentFleet;

/// <summary>Reads a web response body up to a size limit and truncates the text for the model.</summary>
internal static partial class WebTools
{
    private static async Task<string> ReadBoundedBodyAsync(HttpContent content, CancellationToken cancellationToken)
    {
        await using Stream input = await content.ReadAsStreamAsync(cancellationToken);
        using var output = new MemoryStream();
        byte[] buffer = new byte[8192];
        while (output.Length < MaxFetchBytes)
        {
            int count = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, MaxFetchBytes - output.Length)), cancellationToken);
            if (count == 0)
            {
                break;
            }

            await output.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
        }

        Encoding encoding = Encoding.UTF8;
        string? charset = content.Headers.ContentType?.CharSet?.Trim('"');
        if (!string.IsNullOrWhiteSpace(charset))
        {
            try
            {
                encoding = Encoding.GetEncoding(charset);
            }
            catch (ArgumentException)
            {
                // A bad charset label should not make an otherwise readable page unusable.
            }
        }

        return encoding.GetString(output.GetBuffer(), 0, (int)output.Length);
    }

    private static string Truncate(string text, string url)
    {
        if (text.Length <= MaxFetchCharacters)
        {
            return text;
        }

        return text[..MaxFetchCharacters] +
            $"\n\n[truncated: {url} returned {text.Length} characters, showing first {MaxFetchCharacters}]";
    }
}
