namespace AgentFleet;

/// <summary>One message of a training example: its role and its text.</summary>
internal sealed record DatasetMessage(string Role, string Content);

/// <summary>
/// One training example as the preview shows it. Source is "file" for a line of an uploaded JSONL file, or "chat" for a saved chat.
/// Flags names what the scan found; "secret" means the text looks like a key, token or password and is left out by default.
/// </summary>
internal sealed record DatasetExample(
    int Index,
    string Source,
    string? ChatTitle,
    IReadOnlyList<DatasetMessage> Messages,
    IReadOnlyList<string> Flags);

/// <summary>A problem with one line of the file (Line is its 1-based number) or with one picked chat (Line is null).</summary>
internal sealed record DatasetLineError(int? Line, string Message);

/// <summary>The input of a preview: an uploaded JSONL text, the saved chats picked, or both. Nothing is saved.</summary>
internal sealed record DatasetPreviewRequest(string? Jsonl, List<string>? ChatIds);

/// <summary>The examples the input gives, in order (file lines first, then chats), and the problems found.</summary>
internal sealed record DatasetPreviewResult(IReadOnlyList<DatasetExample> Examples, IReadOnlyList<DatasetLineError> Errors);

/// <summary>
/// The body of a save. The examples are derived again from the same input; Excluded and IncludeFlagged refer to the indexes the preview gave.
/// </summary>
internal sealed record DatasetCreateRequest(
    string? Name,
    string? Jsonl,
    List<string>? ChatIds,
    List<int>? Excluded,
    List<int>? IncludeFlagged);

/// <summary>A saved dataset: its identifier, name, number of examples and when it was saved.</summary>
internal sealed record ModelLabDatasetRecord(string Id, string Name, int Examples, DateTimeOffset CreatedUtc);

/// <summary>
/// The length of every example of a dataset in tokens, in the order of the file. Approximate: a model counts its tokens in its own way.
/// </summary>
internal sealed record ModelLabDatasetLengths(bool Approximate, IReadOnlyList<int> Lengths);
