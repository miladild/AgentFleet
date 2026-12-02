using System.Text;

namespace AgentFleet.Tests;

public sealed partial class BenchResultsTests
{
    [Fact]
    public async Task A_body_over_the_size_limit_is_refused_with_413_and_a_reason()
    {
        using var body = new MemoryStream(new byte[BenchResultStore.MaximumBodyBytes + 1]);

        BenchImportRefusedException refused = await Assert.ThrowsAsync<BenchImportRefusedException>(
            () => Store().ImportAsync(body, Now, CancellationToken.None));

        Assert.Equal(413, refused.StatusCode);
        Assert.Contains("8 MB", refused.Message);
    }

    [Fact]
    public async Task A_results_file_over_2_MB_is_refused_with_413_and_a_reason()
    {
        string tooLarge = new('x', BenchResultStore.MaximumResultsBytes + 1);

        BenchImportRefusedException refused = await Assert.ThrowsAsync<BenchImportRefusedException>(() => Import(Store(), tooLarge));

        Assert.Equal(413, refused.StatusCode);
        Assert.Contains("2 MB", refused.Message);
    }

    [Fact]
    public async Task A_results_file_of_exactly_2_MB_is_accepted()
    {
        string row = Line(1, "slugify", "done", true);
        string padded = row + "\n" + new string(' ', BenchResultStore.MaximumResultsBytes - row.Length - 1);

        BenchImportResult result = await Import(Store(), padded, Run(("example-node-a", "model-alpha")));

        Assert.Equal(1, result.Imported);
    }

    [Fact]
    public async Task An_empty_results_file_is_refused_with_400()
    {
        BenchImportRefusedException refused = await Assert.ThrowsAsync<BenchImportRefusedException>(() => Import(Store(), " \n\t "));

        Assert.Equal(400, refused.StatusCode);
    }

    [Fact]
    public async Task A_body_that_is_not_an_import_or_a_run_record_is_refused_with_400()
    {
        BenchResultStore store = Store();

        BenchImportRefusedException notJson = await Assert.ThrowsAsync<BenchImportRefusedException>(
            () => store.ImportAsync(new MemoryStream(Encoding.UTF8.GetBytes("not json")), Now, CancellationToken.None));
        BenchImportRefusedException notObject = await Assert.ThrowsAsync<BenchImportRefusedException>(
            () => Import(store, Line(1, "slugify", "done", true), "[1, 2]"));

        Assert.Equal(400, notJson.StatusCode);
        Assert.Equal(400, notObject.StatusCode);
    }

    [Fact]
    public async Task A_label_of_more_than_80_characters_is_refused_and_80_is_accepted()
    {
        string run = Run(("example-node-a", "model-alpha"));

        BenchImportRefusedException refused = await Assert.ThrowsAsync<BenchImportRefusedException>(
            () => Import(Store(), Line(1, "slugify", "done", true), run, label: new string('l', 81)));
        BenchImportResult accepted = await Import(Store(), Line(2, "slugify", "done", true), run, label: new string('l', 80));

        Assert.Equal(400, refused.StatusCode);
        Assert.Equal(1, accepted.Imported);
    }

    [Fact]
    public async Task A_label_is_counted_in_characters_so_80_emoji_are_accepted_and_81_are_refused()
    {
        string run = Run(("example-node-a", "model-alpha"));
        string eighty = string.Concat(Enumerable.Repeat("\U0001F600", 80));

        BenchImportRefusedException refused = await Assert.ThrowsAsync<BenchImportRefusedException>(
            () => Import(Store(), Line(1, "slugify", "done", true), run, label: eighty + "\U0001F600"));
        BenchImportResult accepted = await Import(Store(), Line(2, "slugify", "done", true), run, label: eighty);

        Assert.Equal(400, refused.StatusCode);
        Assert.Equal(1, accepted.Imported);
    }
}
