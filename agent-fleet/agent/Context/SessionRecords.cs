using System.Text.Json;

namespace AgentFleet;

/// <summary>A chat session as the session list shows it: its id, title, times and message count.</summary>
internal sealed record SessionSummary(
    string Id,
    string Title,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    int MessageCount);

/// <summary>A chat session with its full message list, as it is stored.</summary>
internal sealed record SessionRecord(
    string Id,
    string Title,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    JsonElement Messages);
