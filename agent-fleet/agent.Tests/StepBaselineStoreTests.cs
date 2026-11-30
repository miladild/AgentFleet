using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

// Step baselines on disk: round trips, first write wins, stop marks, and what a damaged or hostile stored file does.
public sealed class StepBaselineStoreTests : IDisposable
{
    private const string PlanId = "0123456789abcdef0123456789abcdef";
    private const string OtherPlanId = "fedcba9876543210fedcba9876543210";
    private const string StepFingerprint = "step-fingerprint";
    private static readonly DateTimeOffset Taken = new(2026, 11, 30, 3, 0, 0, TimeSpan.Zero);

    private readonly string _base = Path.Combine(Path.GetTempPath(), "fleet-baseline-store-" + Guid.NewGuid().ToString("N"));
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

    // Every part survives a save and a load, and the paths come back as full paths.
    [Fact]
    public void A_saved_baseline_loads_with_every_part_and_full_paths()
    {
        Assert.True(_store.Save(PlanId, 1, _project, Baseline()));

        StepBaseline? loaded = Load(1, out string? whyNot);

        Assert.Null(whyNot);
        Assert.NotNull(loaded);
        Assert.Equal(StepFingerprint, loaded.StepFingerprint);
        Assert.Equal(Taken, loaded.TakenUtc);
        Assert.True(loaded.FilesAtStart.SetEquals(new HashSet<string>(PathComparer) { Full("src/a.ts"), Full("package.json") }));
        Assert.Equal("export const a = 0;\n", loaded.ContentAtStart[Full("src/a.ts")]);
        Assert.Equal(new[] { Full("src/new.ts") }, loaded.FilesToCreate);

        Assert.NotNull(loaded.Work);
        Assert.Equal("0123abcd0123abcd0123abcd0123abcd01234567", loaded.Work.Head);
        Assert.Equal("export const x = 1;\n", Encoding.UTF8.GetString(loaded.Work.Files[Full("src/x.ts")]));
        Assert.Equal("# notes\n", Encoding.UTF8.GetString(loaded.Work.Files[Full("notes.md")]));
        Assert.True(loaded.Work.Untracked.SetEquals(new HashSet<string>(PathComparer) { Full("src/x.ts") }));
        Assert.True(loaded.Work.Deleted.SetEquals(new HashSet<string>(PathComparer) { Full("old/removed.ts") }));
        Assert.True(loaded.Work.Uncaptured.SetEquals(new HashSet<string>(PathComparer) { Full("assets/big.bin") }));
    }

    // The first baseline stays; a second save for the same step is refused on disk.
    [Fact]
    public void A_second_save_for_the_same_step_does_not_replace_the_first()
    {
        Assert.True(_store.Save(PlanId, 1, _project, Baseline("first")));
        Assert.False(_store.Save(PlanId, 1, _project, Baseline("second")));

        StepBaseline? loaded = _store.Load(PlanId, 1, _project, "first", out string? whyNot);

        Assert.Null(whyNot);
        Assert.NotNull(loaded);
        Assert.Equal("first", loaded.StepFingerprint);
    }

    // A damaged file reads as absent, with a reason.
    [Fact]
    public void Corrupt_json_loads_as_absent_with_a_reason()
    {
        Assert.True(_store.Save(PlanId, 1, _project, Baseline()));
        File.WriteAllText(BaselinePath(1), "{ this is not json");

        Assert.Null(Load(1, out string? whyNot));
        Assert.False(string.IsNullOrWhiteSpace(whyNot));
    }

    [Fact]
    public void An_unknown_version_loads_as_absent_with_a_reason()
    {
        Assert.True(_store.Save(PlanId, 1, _project, Baseline()));
        EditBaseline(1, json => json["version"] = 2);

        Assert.Null(Load(1, out string? whyNot));
        Assert.NotNull(whyNot);
        Assert.Contains("version", whyNot);
    }

    [Fact]
    public void A_step_fingerprint_mismatch_loads_as_absent_with_a_reason()
    {
        Assert.True(_store.Save(PlanId, 1, _project, Baseline("edited step")));

        StepBaseline? loaded = Load(1, out string? whyNot);

        Assert.Null(loaded);
        Assert.False(string.IsNullOrWhiteSpace(whyNot));
    }

    // A blob whose bytes changed, or that is missing, puts its path in Uncaptured and keeps the rest.
    [Fact]
    public void A_blob_whose_bytes_changed_moves_its_path_to_uncaptured_and_keeps_the_rest()
    {
        Assert.True(_store.Save(PlanId, 1, _project, Baseline()));
        File.WriteAllText(BlobPath(1, Encoding.UTF8.GetBytes("export const x = 1;\n")), "tampered");

        StepBaseline? loaded = Load(1, out string? whyNot);

        Assert.Null(whyNot);
        Assert.NotNull(loaded?.Work);
        Assert.False(loaded.Work.Files.ContainsKey(Full("src/x.ts")));
        Assert.Contains(Full("src/x.ts"), loaded.Work.Uncaptured);
        Assert.Contains(Full("assets/big.bin"), loaded.Work.Uncaptured);
        Assert.Equal("# notes\n", Encoding.UTF8.GetString(loaded.Work.Files[Full("notes.md")]));
        Assert.Equal("export const a = 0;\n", loaded.ContentAtStart[Full("src/a.ts")]);
    }

    [Fact]
    public void A_missing_blob_moves_its_path_to_uncaptured()
    {
        Assert.True(_store.Save(PlanId, 1, _project, Baseline()));
        File.Delete(BlobPath(1, Encoding.UTF8.GetBytes("export const x = 1;\n")));

        StepBaseline? loaded = Load(1, out string? whyNot);

        Assert.Null(whyNot);
        Assert.NotNull(loaded?.Work);
        Assert.False(loaded.Work.Files.ContainsKey(Full("src/x.ts")));
        Assert.Contains(Full("src/x.ts"), loaded.Work.Uncaptured);
    }

    private string BlobPath(int stepId, byte[] bytes) =>
        Path.Combine(StepFolder(stepId), "blobs", Convert.ToHexString(SHA256.HashData(bytes)));

    // A save leaves no temporary file behind, and the plan folder is removed whole.
    [Fact]
    public void A_save_leaves_no_temporary_file_behind()
    {
        Assert.True(_store.Save(PlanId, 1, _project, Baseline()));

        Assert.Empty(Directory.GetFiles(_plans, "*.tmp", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(Path.Combine(StepFolder(1), "blobs"), "*.tmp"));
    }

    [Fact]
    public void Delete_plan_removes_that_plans_folder_and_no_other()
    {
        Assert.True(_store.Save(PlanId, 1, _project, Baseline()));
        Assert.True(_store.Save(PlanId, 2, _project, Baseline()));
        Assert.True(_store.Save(OtherPlanId, 1, _project, Baseline()));

        _store.DeletePlan(PlanId);

        Assert.False(Directory.Exists(Path.Combine(_plans, "step-baselines", PlanId)));
        Assert.NotNull(_store.Load(OtherPlanId, 1, _project, StepFingerprint, out _));
    }

    [Fact]
    public void Delete_removes_one_step_and_the_listing_follows()
    {
        Assert.True(_store.Save(PlanId, 1, _project, Baseline()));
        Assert.True(_store.Save(PlanId, 2, _project, Baseline()));

        _store.Delete(PlanId, 1);

        Assert.Equal(new[] { 2 }, _store.StepIds(PlanId).ToArray());
        Assert.Equal(new[] { PlanId }, _store.PlanIds().ToArray());
    }

    [Theory]
    [InlineData("")]
    [InlineData("../plan")]
    [InlineData("0123456789ABCDEF0123456789ABCDEF")]
    [InlineData("0123456789abcdef0123456789abcde")]
    [InlineData("0123456789abcdef0123456789abcdef/..")]
    public void An_invalid_plan_id_saves_nothing_and_throws_nothing(string planId)
    {
        Assert.False(_store.Save(planId, 1, _project, Baseline()));
        Assert.Null(_store.Load(planId, 1, _project, StepFingerprint, out string? whyNot));
        Assert.False(string.IsNullOrWhiteSpace(whyNot));
        Assert.False(_store.SaveStopMark(planId, 1, "fingerprint"));
        Assert.Null(_store.TakeStopMark(planId, 1));
        _store.Delete(planId, 1);
        _store.DeletePlan(planId);

        Assert.False(Directory.Exists(Path.Combine(_plans, "step-baselines")));
    }

    [Fact]
    public void A_step_id_below_one_saves_nothing()
    {
        Assert.False(_store.Save(PlanId, 0, _project, Baseline()));
        Assert.False(_store.SaveStopMark(PlanId, 0, "fingerprint"));

        Assert.False(Directory.Exists(Path.Combine(_plans, "step-baselines")));
    }

    // A stop mark is returned once, then it is gone.
    [Fact]
    public void A_stop_mark_is_returned_once_then_gone()
    {
        Assert.True(_store.SaveStopMark(PlanId, 1, "ABCDEF"));

        Assert.Equal("ABCDEF", _store.TakeStopMark(PlanId, 1));
        Assert.Null(_store.TakeStopMark(PlanId, 1));
    }

    [Fact]
    public void A_stop_mark_without_a_fingerprint_reads_as_empty_so_the_caller_retakes()
    {
        Assert.True(_store.SaveStopMark(PlanId, 1, null));

        Assert.Equal(string.Empty, _store.TakeStopMark(PlanId, 1));
    }

    [Fact]
    public void A_damaged_stop_mark_reads_as_empty_so_the_caller_retakes()
    {
        Assert.True(_store.SaveStopMark(PlanId, 1, "ABCDEF"));
        File.WriteAllText(Path.Combine(StepFolder(1), "stopped.json"), "{ broken");

        Assert.Equal(string.Empty, _store.TakeStopMark(PlanId, 1));
        Assert.Null(_store.TakeStopMark(PlanId, 1));
    }

    [Fact]
    public void A_path_outside_the_project_is_not_saved()
    {
        var outside = new StepBaseline(
            StepFingerprint,
            Taken,
            new HashSet<string>(PathComparer) { Path.GetFullPath(Path.Combine(_base, "outside.txt")) },
            new Dictionary<string, string>(PathComparer),
            [],
            null);

        Assert.False(_store.Save(PlanId, 1, _project, outside));
        Assert.False(File.Exists(BaselinePath(1)));
    }

    // A stored path is untrusted: none may make a read or a write leave the project folder.
    [Theory]
    [MemberData(nameof(EscapingPaths))]
    public void A_stored_path_that_leaves_the_project_makes_the_whole_baseline_absent(string storedPath)
    {
        Assert.True(_store.Save(PlanId, 1, _project, Baseline()));
        EditBaseline(1, json => json["filesAtStart"]!.AsArray()[0] = JsonValue.Create(storedPath));

        Assert.Null(Load(1, out string? whyNot));
        Assert.False(string.IsNullOrWhiteSpace(whyNot));
    }

    private string CreateSecretLink()
    {
        string outside = Path.Combine(_base, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "secret.txt"), "secret");
        Assert.True(CreateDirectoryLink(Path.Combine(_project, "linked"), outside));
        return "linked/secret.txt";
    }

    [Fact]
    public void A_path_through_a_link_inside_the_project_is_not_saved()
    {
        string through = CreateSecretLink();
        var baseline = new StepBaseline(
            StepFingerprint,
            Taken,
            new HashSet<string>(PathComparer) { Full(through) },
            new Dictionary<string, string>(PathComparer),
            [],
            null);

        Assert.False(_store.Save(PlanId, 1, _project, baseline));
        Assert.False(File.Exists(BaselinePath(1)));
    }

    [Theory]
    [InlineData("untracked")]
    [InlineData("deleted")]
    [InlineData("uncaptured")]
    public void A_path_through_a_link_in_a_work_set_is_not_saved(string set)
    {
        string through = CreateSecretLink();
        var linked = new HashSet<string>(PathComparer) { Full(through) };
        var work = new PlanTools.WorkSnapshot(
            "0123abcd0123abcd0123abcd0123abcd01234567",
            new Dictionary<string, byte[]>(PathComparer),
            set == "untracked" ? linked : new HashSet<string>(PathComparer),
            set == "deleted" ? linked : new HashSet<string>(PathComparer),
            set == "uncaptured" ? linked : new HashSet<string>(PathComparer));
        var baseline = new StepBaseline(
            StepFingerprint,
            Taken,
            new HashSet<string>(PathComparer),
            new Dictionary<string, string>(PathComparer),
            [],
            work);

        Assert.False(_store.Save(PlanId, 1, _project, baseline));
        Assert.False(File.Exists(BaselinePath(1)));
    }

    [Fact]
    public void A_stored_path_through_a_link_inside_the_project_is_refused_on_load()
    {
        string through = CreateSecretLink();
        Assert.True(_store.Save(PlanId, 1, _project, Baseline()));
        EditBaseline(1, json => json["filesAtStart"]!.AsArray()[0] = JsonValue.Create(through));

        Assert.Null(Load(1, out string? whyNot));
        Assert.False(string.IsNullOrWhiteSpace(whyNot));
    }

    [Fact]
    public void A_plain_nested_path_still_loads()
    {
        Assert.True(_store.Save(PlanId, 1, _project, Baseline()));

        StepBaseline? loaded = Load(1, out string? whyNot);

        Assert.Null(whyNot);
        Assert.Contains(Full("src/a.ts"), loaded!.FilesAtStart);
    }

    [Theory]
    [MemberData(nameof(BadBlobNames))]
    public void A_blob_name_that_is_not_a_sha256_makes_the_whole_baseline_absent(string blobName)
    {
        Assert.True(_store.Save(PlanId, 1, _project, Baseline()));
        EditBaseline(1, json => json["work"]!["files"]!.AsObject()["src/x.ts"] = JsonValue.Create(blobName));

        Assert.Null(Load(1, out string? whyNot));
        Assert.False(string.IsNullOrWhiteSpace(whyNot));
    }

    [Fact]
    public void A_step_has_no_baseline_before_a_save()
    {
        Assert.False(_store.HasBaseline(PlanId, 1));
    }

    [Fact]
    public void A_saved_step_has_a_baseline()
    {
        Assert.True(_store.Save(PlanId, 1, _project, Baseline()));

        Assert.True(_store.HasBaseline(PlanId, 1));
        Assert.False(_store.HasBaseline(PlanId, 2));
    }

    [Fact]
    public void A_damaged_baseline_file_still_counts_as_a_baseline()
    {
        Assert.True(_store.Save(PlanId, 1, _project, Baseline()));
        File.WriteAllText(BaselinePath(1), "{ this is not json");

        Assert.True(_store.HasBaseline(PlanId, 1));
    }

    [Fact]
    public void A_deleted_step_has_no_baseline()
    {
        Assert.True(_store.Save(PlanId, 1, _project, Baseline()));

        _store.Delete(PlanId, 1);

        Assert.False(_store.HasBaseline(PlanId, 1));
    }

    [Theory]
    [InlineData("0123456789ABCDEF0123456789ABCDEF")]
    [InlineData("0123456789abcdef0123456789abcde")]
    [InlineData("0123456789abcdef0123456789abcdef/..")]
    public void An_invalid_plan_id_has_no_baseline(string planId)
    {
        Assert.False(_store.HasBaseline(planId, 1));
    }

    [Fact]
    public void A_step_id_below_one_has_no_baseline()
    {
        Assert.True(_store.Save(PlanId, 1, _project, Baseline()));

        Assert.False(_store.HasBaseline(PlanId, 0));
    }

    [Fact]
    public void A_stop_mark_alone_is_not_a_baseline()
    {
        Assert.True(_store.SaveStopMark(PlanId, 1, "ABCDEF"));

        Assert.False(_store.HasBaseline(PlanId, 1));
    }
}
