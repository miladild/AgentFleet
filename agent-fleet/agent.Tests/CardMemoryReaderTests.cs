namespace AgentFleet.Tests;

/// <summary>What nvidia-smi's answer means, and what a missing or failing nvidia-smi does. The program is never run here.</summary>
public sealed class CardMemoryReaderTests
{
    private static Task<CardMemoryReading> ReadAsync(string? program, QuickProcess.Result? result, bool hasCard) =>
        CardMemoryReader.ReadAsync(() => program, (_, _) => Task.FromResult(result), _ => Task.FromResult(hasCard), CancellationToken.None);

    [Theory]
    [InlineData("1894, 16376\r\n", 1894, 16376)]
    [InlineData("1894, 16376\n100, 8192\n", 1994, 24568)]
    public void The_cards_are_added_together(string output, int used, int total) =>
        Assert.Equal(new CardMemory(used, total), CardMemoryReader.Parse(output));

    [Theory]
    [InlineData("")]
    [InlineData("No devices were found")]
    [InlineData("[N/A], 16376")]
    [InlineData("1894, 16376\nbroken")]
    [InlineData("0, 0")]
    public void Anything_else_is_no_reading(string output) => Assert.Null(CardMemoryReader.Parse(output));

    [Fact]
    public async Task The_figures_are_read_without_asking_whether_there_is_a_card()
    {
        CardMemoryReading reading = await ReadAsync("nvidia-smi", new QuickProcess.Result(0, "1894, 16376", string.Empty, TimedOut: false), hasCard: false);

        Assert.Equal(14482, reading.Memory?.FreeMiB);
        Assert.True(reading.HasCard);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Without_figures_it_is_a_failure_only_on_a_computer_with_such_a_card(bool hasCard)
    {
        CardMemoryReading expected = hasCard ? CardMemoryReading.Failed : CardMemoryReading.NoCard;

        Assert.Equal(expected, await ReadAsync(null, null, hasCard));
        Assert.Equal(expected, await ReadAsync("nvidia-smi", null, hasCard));
        Assert.Equal(expected, await ReadAsync("nvidia-smi", new QuickProcess.Result(9, "1, 2", string.Empty, TimedOut: false), hasCard));
        Assert.Equal(expected, await ReadAsync("nvidia-smi", new QuickProcess.Result(-1, string.Empty, string.Empty, TimedOut: true), hasCard));
    }
}
