namespace AgentFleet.Tests;

/// <summary>When a training runner is ended for its graphics card or for its silence. The clock is moved by hand, and the card is a figure in the test.</summary>
public sealed class ModelLabRunnerWatchTests
{
    private const int Total = 16376;
    private const int Learning = 12000;
    private const int NearlyFull = Total - ModelLabRunnerWatch.ReserveMiB + 1;

    private readonly ManualClock _clock = new();
    private readonly ModelLabRunnerWatch _watch;
    private CardMemoryReading _card = Used(Learning);
    private string _output = "step 1";
    private int _reads;

    public ModelLabRunnerWatchTests() => _watch = new ModelLabRunnerWatch(
        _ =>
        {
            _reads++;
            return Task.FromResult(_card);
        },
        _clock);

    private static CardMemoryReading Used(int mib) => new(true, new CardMemory(mib, Total));

    private Task<string?> LookAsync(CardMemoryReading card)
    {
        _card = card;
        return NextLookAsync();
    }

    private Task<string?> NextLookAsync()
    {
        _clock.Advance(ModelLabRunnerWatch.LookEvery);
        return _watch.LookAsync(() => _output);
    }

    [Fact]
    public async Task The_card_is_read_once_in_each_interval()
    {
        Assert.Null(await _watch.LookAsync(() => _output));
        Assert.Equal(0, _reads);

        await NextLookAsync();
        await _watch.LookAsync(() => _output);
        Assert.Equal(1, _reads);
    }

    [Fact]
    public async Task A_card_that_is_nearly_full_twice_in_a_row_ends_the_runner()
    {
        Assert.Null(await LookAsync(Used(NearlyFull)));
        string? reason = await LookAsync(Used(NearlyFull));

        Assert.Contains($"{NearlyFull} of {Total} MiB", reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_reading_of_a_nearly_full_card_or_one_that_leaves_the_reserve_does_not_end_it()
    {
        Assert.Null(await LookAsync(Used(NearlyFull)));
        Assert.Null(await LookAsync(Used(NearlyFull - 1)));
        Assert.Null(await LookAsync(Used(NearlyFull)));
        Assert.Null(await LookAsync(Used(Learning)));
    }

    [Fact]
    public async Task A_failed_read_is_not_a_bad_reading_and_does_not_make_up_for_one()
    {
        Assert.Null(await LookAsync(CardMemoryReading.Failed));
        Assert.Null(await LookAsync(CardMemoryReading.Failed));
        Assert.Null(await LookAsync(Used(NearlyFull)));
        Assert.Null(await LookAsync(CardMemoryReading.Failed));
        Assert.NotNull(await LookAsync(Used(NearlyFull)));
    }

    [Fact]
    public async Task A_runner_that_writes_nothing_for_half_an_hour_is_ended_and_one_that_writes_is_not()
    {
        int looks = (int)(ModelLabRunnerWatch.QuietLimit / ModelLabRunnerWatch.LookEvery);
        for (int look = 0; look < looks; look++)
        {
            Assert.Null(await NextLookAsync());
        }

        _output = "step 2";
        for (int look = 0; look < looks; look++)
        {
            Assert.Null(await NextLookAsync());
        }

        Assert.Contains("30 minutes", await NextLookAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_computer_that_slept_for_hours_does_not_end_the_runner()
    {
        await NextLookAsync();
        _clock.Advance(TimeSpan.FromHours(8));

        Assert.Null(await _watch.LookAsync(() => _output));
    }

    [Fact]
    public async Task A_quiet_runner_is_ended_also_where_the_card_is_never_read()
    {
        var watch = new ModelLabRunnerWatch(readMemory: null, _clock);
        string? reason = null;
        for (int look = 0; reason is null && look < 1000; look++)
        {
            _clock.Advance(ModelLabRunnerWatch.LookEvery);
            reason = await watch.LookAsync(() => _output);
        }

        Assert.NotNull(reason);
    }
}
