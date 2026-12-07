using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>
/// What the start of one request to a model server looked like, as short hashes and numbers only (never the text), so a run log
/// can show whether two calls shared the part of the prompt a server can reuse from its cache.
/// </summary>
/// <param name="Tools">Hash of the names of the tools sent, in the order sent.</param>
/// <param name="System">Hash of the instructions and the leading system messages sent, not counting the injected context block.</param>
/// <param name="Context">Hash of the injected context block, or "none" when the request carries none.</param>
/// <param name="NumCtx">The context window the request asked for, or -1 when it names none.</param>
/// <param name="Messages">The number of messages sent.</param>
internal readonly record struct PrefixSample(string Tools, string System, string Context, int NumCtx, int Messages)
{
    /// <summary>The text a hash stands for when there is nothing to hash.</summary>
    internal const string None = "none";

    /// <summary>Describes a request as it is about to be sent: its final messages and options, and the context block the router added.</summary>
    /// <param name="messages">The messages sent.</param>
    /// <param name="options">The options sent, with the window size already chosen.</param>
    /// <param name="injection">The context block the router added to the messages, or null.</param>
    public static PrefixSample Of(IReadOnlyList<ChatMessage> messages, ChatOptions? options, string? injection)
    {
        string context = None;
        using var system = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        if (!string.IsNullOrEmpty(options?.Instructions))
        {
            Append(system, options.Instructions);
        }

        bool injectionSeen = false;
        for (int index = 0; index < messages.Count && messages[index].Role == ChatRole.System; index++)
        {
            string text = messages[index].Text;
            if (!injectionSeen && injection is not null && string.Equals(text, injection, StringComparison.Ordinal))
            {
                injectionSeen = true;
                context = Hash(text);
                continue;
            }

            Append(system, text);
        }

        using var tools = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (AITool tool in options?.Tools ?? [])
        {
            Append(tools, tool.Name);
        }

        return new PrefixSample(Short(tools), Short(system), context, NumCtxOf(options), messages.Count);
    }

    /// <summary>The first eight hex characters of the SHA-256 of a text.</summary>
    internal static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)), 0, 4);

    private static void Append(IncrementalHash hash, string text)
    {
        hash.AppendData(Encoding.UTF8.GetBytes(text));
        hash.AppendData("\n"u8);
    }

    private static string Short(IncrementalHash hash) => Convert.ToHexStringLower(hash.GetHashAndReset(), 0, 4);

    /// <summary>The context window the request asked for, or -1 when it names none or the value is not a usable number; never throws.</summary>
    internal static int NumCtxOf(ChatOptions? options)
    {
        try
        {
            return options?.AdditionalProperties is { } properties && properties.TryGetValue("num_ctx", out object? value) && value is IConvertible number
                ? number.ToInt32(CultureInfo.InvariantCulture)
                : -1;
        }
        catch (Exception exception) when (exception is FormatException or OverflowException or InvalidCastException)
        {
            return -1;
        }
    }
}

/// <summary>The prefix samples of one round's model calls, counted by value so the run log can say how many calls shared each.</summary>
internal sealed class PrefixTally
{
    private readonly Dictionary<string, int> _tools = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _system = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _context = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _numCtx = new(StringComparer.Ordinal);
    private int _calls;
    private int _fewest = int.MaxValue;
    private int _most;

    /// <summary>Adds one request. Not thread safe: the caller locks.</summary>
    public void Add(PrefixSample sample)
    {
        _calls++;
        Count(_tools, sample.Tools);
        Count(_system, sample.System);
        Count(_context, sample.Context);
        Count(_numCtx, sample.NumCtx < 0 ? PrefixSample.None : sample.NumCtx.ToString(CultureInfo.InvariantCulture));
        _fewest = Math.Min(_fewest, sample.Messages);
        _most = Math.Max(_most, sample.Messages);
    }

    /// <summary>
    /// A clause for the run log, for example " prefix: tools=ab12cd34 system=0f1e2d3c context=ab12cd34 x9, ef56ab78 x1 num_ctx=24576 messages=5..17".
    /// A single call shows plain values; several calls show each distinct value with the number of calls that had it. Empty when no
    /// request was recorded.
    /// </summary>
    public string Describe()
    {
        if (_calls == 0)
        {
            return string.Empty;
        }

        string messages = _fewest == _most ? _most.ToString(CultureInfo.InvariantCulture)
            : string.Create(CultureInfo.InvariantCulture, $"{_fewest}..{_most}");
        return $" prefix: tools={List(_tools)} system={List(_system)} context={List(_context)} num_ctx={List(_numCtx)} messages={messages}";
    }

    private static void Count(Dictionary<string, int> counts, string value) =>
        counts[value] = counts.GetValueOrDefault(value) + 1;

    // One value alone is shown as it is; with more calls each value carries how many calls had it.
    private string List(Dictionary<string, int> counts) =>
        _calls == 1
            ? counts.Keys.First()
            : string.Join(", ", counts.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => string.Create(CultureInfo.InvariantCulture, $"{pair.Key} x{pair.Value}")));
}
