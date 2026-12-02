using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

public sealed partial class StepBaselineStoreTests : IDisposable
{
// Step baselines on disk: round trips, first write wins, stop marks, and what a damaged or hostile stored file does.

    private const string PlanId = "0123456789abcdef0123456789abcdef";
    private const string OtherPlanId = "fedcba9876543210fedcba9876543210";
    private const string StepFingerprint = "step-fingerprint";
    private static readonly DateTimeOffset Taken = new(2026, 11, 30, 3, 0, 0, TimeSpan.Zero);

    private readonly string _base = ScratchPaths.Unique("fleet-baseline-store-");
    private readonly string _plans;
    private readonly string _project;
    private readonly StepBaselineStore _store;

    public StepBaselineStoreTests()
    {
        _plans = Path.Combine(_base, "plans");
        _project = Path.Combine(_base, "project");
        Directory.CreateDirectory(_plans);
        Directory.CreateDirectory(_project);
        _store = new StepBaselineStore(_plans, NullLogger.Instance);
    }

    public void Dispose() => Directory.Delete(_base, recursive: true);

    private static StringComparer PathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private string Full(string relative) => Path.GetFullPath(Path.Combine(_project, relative));

    private string StepFolder(int stepId) => Path.Combine(_plans, "step-baselines", PlanId, stepId.ToString());

    private string BaselinePath(int stepId) => Path.Combine(StepFolder(stepId), "baseline.json");

    private StepBaseline Baseline(string stepFingerprint = StepFingerprint)
    {
        var files = new Dictionary<string, byte[]>(PathComparer)
        {
            [Full("src/x.ts")] = Encoding.UTF8.GetBytes("export const x = 1;\n"),
            [Full("notes.md")] = Encoding.UTF8.GetBytes("# notes\n"),
        };
        var work = new PlanTools.WorkSnapshot(
            "0123abcd0123abcd0123abcd0123abcd01234567",
            files,
            new HashSet<string>(PathComparer) { Full("src/x.ts") },
            new HashSet<string>(PathComparer) { Full("old/removed.ts") },
            new HashSet<string>(PathComparer) { Full("assets/big.bin") });
        return new StepBaseline(
            stepFingerprint,
            Taken,
            new HashSet<string>(PathComparer) { Full("src/a.ts"), Full("package.json") },
            new Dictionary<string, string>(PathComparer) { [Full("src/a.ts")] = "export const a = 0;\n" },
            [Full("src/new.ts")],
            work);
    }

    private StepBaseline? Load(int stepId, out string? whyNot) =>
        _store.Load(PlanId, stepId, _project, StepFingerprint, out whyNot);

    // Rewrites the stored file as JSON, so a test can damage exactly one field.
    private void EditBaseline(int stepId, Action<JsonObject> edit)
    {
        JsonObject json = JsonNode.Parse(File.ReadAllText(BaselinePath(stepId)))!.AsObject();
        edit(json);
        File.WriteAllText(BaselinePath(stepId), json.ToJsonString());
    }

    private static bool CreateDirectoryLink(string link, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(link, target);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
        }

        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        // A junction needs no special privilege on Windows.
        using Process process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode == 0;
    }

    public static TheoryData<string> EscapingPaths => new()
    {
        "../outside.txt",
        "src/../../outside.txt",
        "src/../a.ts",
        "/outside.txt",
        "\\outside.txt",
        "C:\\outside.txt",
        "C:outside.txt",
        "\\\\server\\share\\file.txt",
        "",
        "src//a.ts",
        "src/./a.ts",
        "src/a.ts:stream",
        "src/a\0.ts",
    };

    public static TheoryData<string> BadBlobNames => new()
    {
        "../../secret",
        "..\\..\\secret",
        "",
        "ABC",
        "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
        "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEG",
    };

    private string BlobPath(int stepId, byte[] bytes) =>
        Path.Combine(StepFolder(stepId), "blobs", Convert.ToHexString(SHA256.HashData(bytes)));

    private string CreateSecretLink()
    {
        string outside = Path.Combine(_base, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "secret.txt"), "secret");
        Assert.True(CreateDirectoryLink(Path.Combine(_project, "linked"), outside));
        return "linked/secret.txt";
    }
}
