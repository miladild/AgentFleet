namespace AgentFleet;

/// <summary>
/// Builds, checks and saves training datasets from an uploaded JSONL text and from saved chats. Nothing is used from a chat
/// unless its id is picked; a preview saves nothing. Examples that look like they hold a secret are flagged and left out
/// of a save unless the caller lists them in IncludeFlagged.
/// </summary>
internal sealed class ModelLabDatasetService : IModelLabDatasets
{
    /// <summary>The most chats one request may pick.</summary>
    public const int MaxChatIds = 20000;

    /// <summary>The shortest dataset name, in characters.</summary>
    public const int MinNameLength = 1;

    /// <summary>The longest dataset name, in characters.</summary>
    public const int MaxNameLength = 60;

    private const int ReadBufferBytes = 64 * 1024;

    private readonly ModelLabDatasetStore _store;
    private readonly Func<string, SessionRecord?> _chats;

    /// <summary>The service reads saved chats through a lookup, so tests can supply chats without the context database.</summary>
    public ModelLabDatasetService(ModelLabDatasetStore store, Func<string, SessionRecord?> chats)
    {
        _store = store;
        _chats = chats;
    }

    /// <summary>The examples the input gives, with flags and problems. Nothing is saved.</summary>
    public DatasetPreviewResult Preview(DatasetPreviewRequest request)
    {
        Derived derived = Derive(request.Jsonl, request.ChatIds);
        return new DatasetPreviewResult(derived.Examples, derived.Errors);
    }

    /// <summary>
    /// Derives the examples again from the same input and saves the ones not excluded and not flagged (or flagged and listed).
    /// Refused while the input has problems, so the saved dataset is exactly what the preview showed as valid.
    /// </summary>
    public ModelLabDatasetRecord Create(DatasetCreateRequest request)
    {
        string name = (request.Name ?? string.Empty).Trim();
        if (name.Length < MinNameLength || name.Length > MaxNameLength)
        {
            throw new ModelLabException(ModelLabFailure.Invalid, $"The name must be {MinNameLength} to {MaxNameLength} characters.");
        }

        Derived derived = Derive(request.Jsonl, request.ChatIds);
        if (derived.Errors.Count > 0)
        {
            throw new ModelLabException(ModelLabFailure.Invalid,
                $"The input has {derived.Errors.Count} problem(s). Remove the picked chats or fix the file, then preview again.");
        }

        var excluded = new HashSet<int>(request.Excluded ?? []);
        var includeFlagged = new HashSet<int>(request.IncludeFlagged ?? []);
        List<DatasetExample> kept = derived.Examples
            .Where(example => !excluded.Contains(example.Index))
            .Where(example => example.Flags.Count == 0 || includeFlagged.Contains(example.Index))
            .ToList();
        if (kept.Count == 0)
        {
            throw new ModelLabException(ModelLabFailure.Invalid, "No examples are left to save.");
        }

        string jsonl = string.Concat(kept.Select(example => ModelLabDatasetParser.ToLine(example.Messages) + "\n"));
        var record = new ModelLabDatasetRecord(ModelLabDatasetStore.NewId(), name, kept.Count, DateTimeOffset.UtcNow);
        _store.Add(record, jsonl);
        return record;
    }

    /// <summary>Every saved dataset, newest first.</summary>
    public IReadOnlyList<ModelLabDatasetRecord> List() => _store.List();

    /// <summary>Deletes a saved dataset and its file. Unknown ids are not found.</summary>
    public void Delete(string id)
    {
        if (!_store.Remove(id))
        {
            throw NoSuchDataset();
        }
    }

    /// <summary>
    /// The approximate length of every example of a saved dataset in tokens. The file is read one line at a time, so a large one
    /// is never in memory as a whole. Unknown ids are not found.
    /// </summary>
    public async Task<ModelLabDatasetLengths> LengthsAsync(string id, CancellationToken ct)
    {
        string path = _store.FilePathOf(id) ?? throw NoSuchDataset();
        var lengths = new List<int>();
        try
        {
            // The dataset can be deleted while it is read.
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, ReadBufferBytes, useAsync: true);
            using var reader = new StreamReader(file);
            while (await reader.ReadLineAsync(ct) is { } line)
            {
                if (!string.IsNullOrWhiteSpace(line))
                {
                    lengths.Add(ModelLabDatasetParser.ApproximateTokens(line));
                }
            }
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            throw NoSuchDataset();
        }

        return new ModelLabDatasetLengths(Approximate: true, lengths);
    }

    /// <summary>The absolute path of a saved dataset's JSONL file, or null when there is no such dataset.</summary>
    public string? FilePathOf(string id) => _store.FilePathOf(id);

    /// <inheritdoc />
    public string? PathFor(string datasetId) => _store.FilePathOf(datasetId);

    private static ModelLabException NoSuchDataset() => new(ModelLabFailure.NotFound, "No dataset has that id.");

    private Derived Derive(string? jsonl, List<string>? chatIds)
    {
        string text = jsonl ?? string.Empty;
        if (ModelLabDatasetParser.ByteCount(text) > ModelLabDatasetParser.MaxInputBytes)
        {
            throw new ModelLabException(ModelLabFailure.TooLarge, "The file is larger than 20 MB.");
        }

        List<string> chats = (chatIds ?? []).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).ToList();
        if (chats.Count > MaxChatIds)
        {
            throw new ModelLabException(ModelLabFailure.Invalid, $"At most {MaxChatIds} chats can be picked at once.");
        }

        if (text.Trim().Length == 0 && chats.Count == 0)
        {
            throw new ModelLabException(ModelLabFailure.Invalid, "Choose a JSONL file or pick at least one chat.");
        }

        var examples = new List<DatasetExample>();
        var errors = new List<DatasetLineError>();

        (List<DatasetMessage[]> fileExamples, List<DatasetLineError> fileErrors) = ModelLabDatasetParser.ParseFile(text);
        errors.AddRange(fileErrors);
        foreach (DatasetMessage[] messages in fileExamples)
        {
            examples.Add(Example(examples.Count, "file", null, messages));
        }

        foreach (string chatId in chats)
        {
            SessionRecord? chat = _chats(chatId);
            if (chat is null)
            {
                errors.Add(new DatasetLineError(null, "A picked chat was not found. Pick the chats again."));
                continue;
            }

            DatasetMessage[]? messages = ModelLabDatasetParser.ChatExample(chat);
            if (messages is null)
            {
                errors.Add(new DatasetLineError(null, $"The chat \"{chat.Title}\" has no user and assistant text, so it cannot be used."));
                continue;
            }

            examples.Add(Example(examples.Count, "chat", chat.Title, messages));
        }

        if (examples.Count > ModelLabDatasetParser.MaxExamples)
        {
            throw new ModelLabException(ModelLabFailure.Invalid, $"A dataset holds at most {ModelLabDatasetParser.MaxExamples} examples.");
        }

        return new Derived(examples, errors);
    }

    private static DatasetExample Example(int index, string source, string? chatTitle, DatasetMessage[] messages)
    {
        bool secret = messages.Any(message => ModelLabSecretScanner.LooksLikeSecret(message.Content));
        return new DatasetExample(index, source, chatTitle, messages, secret ? ["secret"] : []);
    }

    private sealed record Derived(List<DatasetExample> Examples, List<DatasetLineError> Errors);
}
