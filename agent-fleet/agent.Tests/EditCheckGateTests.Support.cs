using System.Text;

namespace AgentFleet.Tests;

/// <summary>
/// The edit check gate: the approved check runs after each file edit, a breaking edit is undone, and a run that stops
/// improving goes back to its best state. Files and the check are fakes; scoring is the runner's own.
/// </summary>
public sealed partial class EditCheckGateTests : IDisposable
{
    private const string Passing = "Exit code: 0\n--- stdout ---\nok";
    private const string Path3 = "src/shop.ts";

    private readonly ScratchFolder _directory = new("edit-check-tests-", ScratchTeardown.IfExists);

    public void Dispose()
    {
        _directory.Dispose();
    }

    private static string Failing(int count) =>
        "Exit code: 1\n--- stdout ---\n" + string.Join('\n', Enumerable.Range(1, count).Select(index => $"✖ shop session case {index} (1ms)"));

    private static string DoesNotLoad => PlanCheckOutputFixtures.Round01;

    private sealed class MemoryFiles : IEditCheckFiles
    {
        private readonly Dictionary<string, byte[]> _store = new(StringComparer.Ordinal);

        public List<string> Writes { get; } = [];

        public bool FailWrites { get; set; }

        /// <summary>Paths that have no key, as a path through a link has none on a worker.</summary>
        public HashSet<string> RefusedKeys { get; } = [];

        /// <summary>Per path, the outcome of each successive read: null succeeds, an exception is thrown.</summary>
        public Dictionary<string, Queue<Exception?>> ReadOutcomes { get; } = new(StringComparer.Ordinal);

        public Task<byte[]?> ReadBytesAsync(string path, CancellationToken cancellationToken)
        {
            if (ReadOutcomes.TryGetValue(Canonical(path), out Queue<Exception?>? outcomes) && outcomes.Count > 0 && outcomes.Dequeue() is { } failure)
            {
                return Task.FromException<byte[]?>(failure);
            }

            return Task.FromResult(_store.TryGetValue(Canonical(path), out byte[]? bytes) ? bytes : null);
        }

        public Task WriteBytesAsync(string path, byte[]? contents, CancellationToken cancellationToken)
        {
            if (FailWrites) throw new IOException("disk full");
            Writes.Add(path);
            if (contents is null) _store.Remove(Canonical(path));
            else _store[Canonical(path)] = contents;
            return Task.CompletedTask;
        }

        public string Canonical(string path) => RefusedKeys.Contains(path) ? throw new WorkerPathRefusedException(path) : path.Replace('\\', '/').TrimStart('.').TrimStart('/').ToLowerInvariant();

        public void Seed(string path, string text) => _store[Canonical(path)] = Encoding.UTF8.GetBytes(text);

        public string? Text(string path) =>
            _store.TryGetValue(Canonical(path), out byte[]? bytes) ? Encoding.UTF8.GetString(bytes) : null;
    }

    /// <summary>A check that answers the given outputs in order, then repeats the last one.</summary>
    private sealed class ScriptedCheck(params string[] outputs)
    {
        private int _next;

        public int Calls { get; private set; }

        public Task<string> RunAsync(CancellationToken cancellationToken)
        {
            Calls++;
            string output = outputs[Math.Min(_next, outputs.Length - 1)];
            _next++;
            return Task.FromResult(output);
        }
    }

    /// <summary>Files that already hold the shop source at its starting text.</summary>
    private static MemoryFiles SeededFiles()
    {
        var files = new MemoryFiles();
        files.Seed(Path3, "v0");
        return files;
    }

    private static EditCheckGate NewGate(MemoryFiles files, Func<CancellationToken, Task<string>> check,
        EditCheckSettings? settings = null, List<string>? log = null, TimeProvider? time = null,
        IReadOnlyList<string>? unchangedListed = null) =>
        new(files, check, output => RoundScore.Of(PlanFailure.FailureSignature(output), output), settings ?? new EditCheckSettings(),
            line => log?.Add(line), time ?? new ManualClock()) { UnchangedListedFiles = unchangedListed ?? [] };

    /// <summary>One model edit as the file tools make it: the gate looks before, the file changes, the gate looks after.</summary>
    private static async Task<string> Write(EditCheckGate gate, MemoryFiles files, string path, string? content)
    {
        await gate.BeforeMutationAsync(path, CancellationToken.None);
        await files.WriteBytesAsync(path, content is null ? null : Encoding.UTF8.GetBytes(content), CancellationToken.None);
        return await gate.AfterMutationAsync(path, $"Wrote {path}", CancellationToken.None);
    }
}
