using System.Text.Json;

namespace AgentFleet.Tests;

/// <summary>The facts behind the page's estimates: the sizes of the listed models and what this computer has.</summary>
public sealed class ModelLabHardwareTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static HardwareInfo Computer(string? gpu = "Test card", double vramGb = 16, double ramGb = 63.7) =>
        new("Test system", "windows", ramGb, gpu, vramGb, UnifiedMemory: false, "models", FreeDiskGb: 1);

    private static ModelLabHardwareReader Reader(Func<HardwareInfo> computer, FakeLabWsl? wsl = null) =>
        new(_ => Task.FromResult(computer()), wsl ?? new FakeLabWsl(), ModelLabTrainingPaths.DefaultDistro, "lab");

    [Fact]
    public void Every_listed_base_has_a_size()
    {
        Assert.All(ModelLabTrainingBases.All, listed => Assert.NotNull(ModelLabModelSizes.Find(listed.Id)));
    }

    [Fact]
    public void A_size_is_written_with_the_names_the_page_reads()
    {
        string json = JsonSerializer.Serialize(ModelLabModelSizes.Find("unsloth/Qwen3-0.6B"), Web);

        Assert.Equal("""{"weightsB":0.6,"layers":28,"width":1024,"loraWidths":18944,"contextBytesPerToken":114688,"tokensPerSecond":9000}""", json);
    }

    [Theory]
    [InlineData("someone/Other-7B")]
    [InlineData(null)]
    public void A_base_the_lab_does_not_list_has_no_size(string? id)
    {
        Assert.Null(ModelLabModelSizes.Find(id));
    }

    [Fact]
    public async Task The_hardware_answers_stated_sizes_and_the_smaller_free_disk_in_decimal_gigabytes()
    {
        var wsl = new FakeLabWsl { Disk = new LabDiskSpace(300_000_000_000, 120_400_000_000) };

        ModelLabHardwareView view = await Reader(() => Computer(vramGb: 15.9), wsl).ReadAsync(CancellationToken.None);

        Assert.Equal("""{"cardName":"Test card","cardGb":16,"ramGb":64,"freeDiskGb":120.4}""", JsonSerializer.Serialize(view, Web));
    }

    [Fact]
    public async Task What_is_not_known_is_null_and_not_zero()
    {
        var wsl = new FakeLabWsl { Disk = new LabDiskSpace(null, 120_000_000_000) };

        ModelLabHardwareView view = await Reader(() => Computer(gpu: null, vramGb: 0, ramGb: 0), wsl).ReadAsync(CancellationToken.None);

        Assert.Equal(new ModelLabHardwareView(null, null, null, null), view);
    }

    [Fact]
    public async Task A_failed_card_reading_leaves_the_disk_in_the_answer()
    {
        var wsl = new FakeLabWsl { Disk = new LabDiskSpace(50_000_000_000, 60_000_000_000) };

        ModelLabHardwareView view = await Reader(() => throw new InvalidOperationException("no answer"), wsl).ReadAsync(CancellationToken.None);

        Assert.Equal(new ModelLabHardwareView(null, null, null, 50), view);
    }
}
