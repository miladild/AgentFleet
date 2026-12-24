namespace AgentFleet.Tests;

// A step that writes the test file its check runs has no baseline: the check then only tells the model the result.
public sealed partial class EditCheckGateTests
{
    private const string NoTestFile = "Exit code: 1\n--- stderr ---\nCould not find 'test/shop.test.ts'";
    private const string ShopTest = "test/shop.test.ts";

    [Fact]
    public async Task A_step_that_writes_its_own_test_hears_the_result_after_each_edit()
    {
        var files = SeededFiles();
        EditCheckGate gate = NewGate(files, new ScriptedCheck(NoTestFile, NoTestFile, Failing(2), Passing).RunAsync);

        string source = await Write(gate, files, Path3, "v1");
        string test = await Write(gate, files, ShopTest, "t1");
        string pass = await Write(gate, files, Path3, "v2");

        Assert.Contains("[The step's check after this edit: it fails and names no failing test.]", source);
        Assert.Contains("Could not find 'test/shop.test.ts'", source);
        Assert.Contains("[The step's check after this edit: 2 failing.]\n✖ shop session case 1", test);
        Assert.Contains("[The step's check passes after this edit.", pass);
        Assert.False(gate.StopRequested);
        EditCheckSummary summary = await gate.FinishAsync(CancellationToken.None);
        Assert.Contains("4 checks, 0 refused, 0 restored, best no baseline (feedback only), not switched off", summary.Describe());
    }

    [Fact]
    public async Task Without_a_baseline_no_edit_is_undone_or_put_back()
    {
        var files = SeededFiles();
        EditCheckGate gate = NewGate(files, new ScriptedCheck(NoTestFile, Failing(1), Passing, Failing(2), DoesNotLoad, Failing(3)).RunAsync);

        for (int edit = 1; edit <= 9; edit++)
        {
            Assert.StartsWith($"Wrote {ShopTest}\n", await Write(gate, files, ShopTest, $"t{edit}"));
        }

        await gate.FinishAsync(CancellationToken.None);
        Assert.Equal("t9", files.Text(ShopTest));
        Assert.False(gate.StopRequested);
    }

    [Fact]
    public async Task The_problem_lines_leave_out_passing_tests()
    {
        const string output = "Exit code: 1\n✔ returns an error for a bad id (1ms)\nok 2 - fails on zero\n✖ adds tax (1ms)\n  expected 11";
        var files = SeededFiles();
        EditCheckGate gate = NewGate(files, new ScriptedCheck(NoTestFile, output).RunAsync);

        string reply = await Write(gate, files, ShopTest, "t1");

        Assert.Contains("✖ adds tax", reply);
        Assert.DoesNotContain("bad id", reply);
        Assert.DoesNotContain("fails on zero", reply);
    }

    [Fact]
    public async Task Without_a_baseline_a_slow_check_tells_its_result_once_and_is_then_switched_off()
    {
        var files = SeededFiles();
        var time = new ManualClock();
        var check = new ScriptedCheck(NoTestFile, Failing(2));
        int runs = 0;
        EditCheckGate gate = NewGate(files, async token =>
        {
            if (++runs == 2) time.Advance(TimeSpan.FromSeconds(21));
            return await check.RunAsync(token);
        }, new EditCheckSettings { MaximumCheckTime = TimeSpan.FromSeconds(20) }, time: time);

        Assert.Contains("2 failing", await Write(gate, files, ShopTest, "t1"));
        Assert.DoesNotContain("failing", await Write(gate, files, ShopTest, "t2"));
        Assert.Equal(2, runs);
    }

    [Fact]
    public async Task Without_a_baseline_a_pass_names_the_listed_files_that_are_left()
    {
        var files = TwoSeededFiles();
        EditCheckGate gate = NewGate(files, new ScriptedCheck(NoTestFile, Passing).RunAsync, unchangedListed: [Path3, Cart]);

        string reply = await Write(gate, files, Path3, "v1");

        Assert.Contains("were not changed: src/cart.ts.", reply);
    }
}
