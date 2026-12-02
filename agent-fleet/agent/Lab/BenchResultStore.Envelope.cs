using System.Text;
using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// Bench result store, the import request side: the JSON envelope, the results text, the label, and reading the request
/// body within its size limit.
/// </summary>
internal sealed partial class BenchResultStore
{
    private static ImportEnvelope ParseEnvelope(byte[] bytes)
    {
        try
        {
            return JsonSerializer.Deserialize<ImportEnvelope>(bytes, JsonOptions)
                ?? throw Refused(StatusCodes.Status400BadRequest, EnvelopeMessage);
        }
        catch (JsonException)
        {
            throw Refused(StatusCodes.Status400BadRequest, EnvelopeMessage);
        }
    }

    private const string EnvelopeMessage = "The import must be a JSON object with resultsJsonl, and optionally run, models and label.";

    private static string ReadResultsText(ImportEnvelope envelope)
    {
        // Some editors start a saved file with a byte-order mark, which is not part of the JSON lines.
        string resultsText = (envelope.ResultsJsonl ?? string.Empty).TrimStart((char)0xFEFF);
        if (Encoding.UTF8.GetByteCount(resultsText) > MaximumResultsBytes)
        {
            throw Refused(StatusCodes.Status413PayloadTooLarge, $"The results file is larger than {MaximumResultsBytes / (1024 * 1024)} MB.");
        }

        if (string.IsNullOrWhiteSpace(resultsText))
        {
            throw Refused(StatusCodes.Status400BadRequest, "The results file is empty.");
        }

        return resultsText;
    }

    private static string? ReadLabel(string? rawLabel)
    {
        string? label = string.IsNullOrWhiteSpace(rawLabel) ? null : rawLabel.Trim();
        // Counted in characters, not UTF-16 units: an emoji is one character to the person who typed it.
        if (label is not null && label.EnumerateRunes().Count() > MaximumLabelLength)
        {
            throw Refused(StatusCodes.Status400BadRequest, $"The label can be at most {MaximumLabelLength} characters.");
        }

        return label;
    }

    private static async Task<byte[]?> ReadBoundedAsync(Stream body, int limit, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[16 * 1024];
        while (true)
        {
            int read = await body.ReadAsync(chunk, cancellationToken);
            if (read == 0) return buffer.ToArray();
            if (buffer.Length + read > limit) return null;
            buffer.Write(chunk, 0, read);
        }
    }

    private sealed record ImportEnvelope(string? ResultsJsonl, JsonElement Run, Dictionary<string, string?>? Models, string? Label);
}
