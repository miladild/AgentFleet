using System.Text;
using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// Keeps imported bench results in a JSON lines file in the lab folder. This part holds the limits, the constructor and
/// the import entry point; the other parts hold the query, storage and row handling.
/// </summary>
internal sealed partial class BenchResultStore
{
    /// <summary>The longest window, in days, that the models endpoint accepts.</summary>
    public const int MaximumDays = 3650;

    /// <summary>The fewest runs a machine and model pair needs before its counts count as enough to judge.</summary>
    public const int MinimumRunsToJudge = 5;

    /// <summary>The largest results text, in bytes, that one import accepts.</summary>
    public const int MaximumResultsBytes = 2 * 1024 * 1024;

    /// <summary>
    /// The largest request body, in bytes. The text is JSON inside the body, where quotes and line breaks are escaped,
    /// so the body allows more than the text.
    /// </summary>
    public const int MaximumBodyBytes = 8 * 1024 * 1024;

    /// <summary>The longest label, in characters.</summary>
    public const int MaximumLabelLength = 80;

    private const string FileName = "bench-results.jsonl";
    private const string NotRecorded = "not recorded";
    private const string Mixed = "mixed";
    private const string Done = "done";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly RunDetails NoRun = new(null, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));

    private readonly string _path;
    private readonly object _gate = new();

    /// <summary>Opens the store in a lab folder, creating the folder when it is missing.</summary>
    /// <param name="labDirectory">The folder that holds the results file.</param>
    public BenchResultStore(string labDirectory)
    {
        string directory = Path.GetFullPath(labDirectory);
        Directory.CreateDirectory(directory);
        _path = Path.Combine(directory, FileName);
    }

    /// <summary>True when the day window is absent or between 1 and <see cref="MaximumDays"/>.</summary>
    public static bool IsValidDays(int? days) => days is null or >= 1 and <= MaximumDays;

    /// <summary>
    /// Keeps the runs of one import that are not stored yet. A run is recognised by its plan id, so importing the same
    /// file again adds nothing. Throws <see cref="BenchImportRefusedException"/> for a body that cannot be an import.
    /// </summary>
    public async Task<BenchImportResult> ImportAsync(Stream body, DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        byte[] bytes = await ReadBoundedAsync(body, MaximumBodyBytes, cancellationToken)
            ?? throw Refused(StatusCodes.Status413PayloadTooLarge, $"The import is larger than {MaximumBodyBytes / (1024 * 1024)} MB.");
        ImportEnvelope envelope = ParseEnvelope(bytes);
        string resultsText = ReadResultsText(envelope);
        string? label = ReadLabel(envelope.Label);

        // The machines and models come from the run record when it has any; the models map is for a batch without one.
        RunDetails run = ParseRun(envelope.Run);
        IReadOnlyDictionary<string, string> models = run.ModelsByNode.Count > 0 ? run.ModelsByNode : ModelMap(envelope.Models);
        List<BenchResultRow> rows = [];
        int skipped = 0;
        foreach (string line in resultsText.Split('\n'))
        {
            // A byte-order mark is not whitespace to Trim, and a joined file can carry one at the top of a later line too.
            string trimmed = line.TrimStart((char)0xFEFF).Trim();
            if (trimmed.Length == 0) continue;
            BenchResultRow? row = ParseRow(trimmed, nowUtc, label, run.StartedAtUtc, models);
            if (row is null) skipped++;
            else rows.Add(row);
        }

        lock (_gate)
        {
            HashSet<string> stored = ReadRows().Select(row => row.PlanId).ToHashSet(StringComparer.Ordinal);
            string importId = Guid.NewGuid().ToString("N");
            List<BenchResultRow> fresh = [];
            int duplicates = 0;
            foreach (BenchResultRow row in rows)
            {
                if (stored.Add(row.PlanId)) fresh.Add(row with { ImportId = importId });
                else duplicates++;
            }

            if (fresh.Count > 0) Append(fresh);
            return new BenchImportResult(fresh.Count, duplicates, skipped, ModelNames(rows));
        }
    }

    private static BenchImportRefusedException Refused(int statusCode, string message) => new(statusCode, message);
}
