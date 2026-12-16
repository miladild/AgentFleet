namespace AgentFleet.Tests;

public sealed class ModelLabTrainingStoreTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "model-lab-training-store-" + Guid.NewGuid().ToString("N"));

    public ModelLabTrainingStoreTests()
    {
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private static ModelLabTrainingJob Stored(string id) => new()
    {
        Id = id,
        Name = "job-" + id,
        BaseModel = "unsloth/Qwen3-0.6B",
        StockModel = "qwen3:0.6b",
        DatasetId = "ds1",
        Status = ModelLabTrainingStatus.Done,
        Stage = "done",
        CreatedUtc = DateTimeOffset.UtcNow,
        Distro = "Ubuntu",
        Home = "/home/tester",
        JobDir = "/home/tester/jobs/" + id,
        DatasetWslPath = "/mnt/c/data.jsonl",
        ScriptWslPath = "/mnt/c/train.py",
    };

    [Fact]
    public void The_store_answers_from_memory_after_one_read_and_replaces_the_cache_on_each_write()
    {
        string path = Path.Combine(_folder, "training.json");
        var store = new ModelLabTrainingStore(path);
        store.Save(Stored("aaa111"));
        Assert.Single(store.List());

        // The file changes behind the store's back: the next reads still come from memory, not from the file.
        File.WriteAllText(path, "{ not json");
        Assert.Equal("aaa111", store.Find("aaa111")!.Id);

        // A write replaces the cache with what it wrote, and a new store reads the file as it stands.
        store.Save(Stored("bbb222"));
        Assert.Equal(new[] { "bbb222", "aaa111" }, store.List().Select(job => job.Id).ToArray());
        Assert.Equal(2, new ModelLabTrainingStore(path).List().Count);
    }

    [Fact]
    public void A_failed_write_drops_the_kept_jobs_so_the_next_read_starts_over_from_the_file()
    {
        string path = Path.Combine(_folder, "training.json");
        string other = Path.Combine(_folder, "other.json");
        var store = new ModelLabTrainingStore(path);
        store.Save(Stored("aaa111"));

        // The file's place is taken by a folder, so the next write cannot land.
        File.Delete(path);
        Directory.CreateDirectory(path);
        Assert.ThrowsAny<Exception>(() => store.Save(Stored("bbb222")));

        // The folder goes and another store writes the file: the kept jobs are not shown, the file is read.
        Directory.Delete(path);
        new ModelLabTrainingStore(other).Save(Stored("ccc333"));
        File.Copy(other, path);
        Assert.Equal(new[] { "ccc333" }, store.List().Select(job => job.Id).ToArray());
    }
}
