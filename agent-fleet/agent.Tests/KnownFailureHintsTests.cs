namespace AgentFleet.Tests;

public sealed class KnownFailureHintsTests
{
    private const string AddressNotAvailable = """
        TypeError: fetch failed
            at node:internal/deps/undici/undici:13510:13 {
          [cause]: Error: connect EADDRNOTAVAIL 127.0.0.1 - Local (0.0.0.0:59389)
              at internalConnect (node:net:1110:16) {
            code: 'EADDRNOTAVAIL',
            address: '127.0.0.1',
            port: 3000
          }
        }
        """;

    private static IReadOnlyList<string> Select(string output, Dictionary<string, int>? given = null) =>
        KnownFailureHints.Select(output, given ?? []);

    [Theory]
    [InlineData("connect EADDRNOTAVAIL 127.0.0.1 - Local (0.0.0.0:5)", "Listen on port 0 and fetch http://127.0.0.1:<port>")]
    [InlineData("Error: listen EADDRINUSE: address already in use :::3000", "fixed port that is already taken")]
    [InlineData("TypeError: fetch failed ... connect ECONNREFUSED 127.0.0.1:3000", "before its server was listening")]
    [InlineData("Error: Cannot find module './store'", "import path is wrong")]
    [InlineData("code: 'ERR_MODULE_NOT_FOUND'", "import path is wrong")]
    [InlineData("Error [ERR_REQUIRE_ESM]: require() of ES Module", "mixes module styles")]
    [InlineData("SyntaxError: Cannot use import statement outside a module", "mixes module styles")]
    public void Each_signature_maps_to_its_hint(string output, string expected)
    {
        Assert.Contains(expected, Assert.Single(Select(output)));
    }

    [Fact]
    public void The_real_address_failure_matches_and_unrelated_output_gives_no_hint()
    {
        Assert.Contains("0.0.0.0", Assert.Single(Select(AddressNotAvailable)));
        Assert.Empty(Select("AssertionError: expected 3 to equal 4"));
        Assert.Empty(Select("connect EADDRNOTAVAIL 10.0.0.5:80"));
        Assert.Empty(Select("ECONNREFUSED without the other part"));
        Assert.Empty(Select(""));
    }

    [Fact]
    public void A_message_carries_at_most_two_hints()
    {
        IReadOnlyList<string> hints = Select("EADDRINUSE ECONNREFUSED fetch failed Cannot find module ERR_REQUIRE_ESM");

        Assert.Equal(2, hints.Count);
    }

    [Fact]
    public void A_hint_is_given_at_most_twice_to_one_step()
    {
        var given = new Dictionary<string, int>();

        Assert.Single(Select(AddressNotAvailable, given));
        Assert.Single(Select(AddressNotAvailable, given));
        Assert.Empty(Select(AddressNotAvailable, given));
    }

    [Fact]
    public void The_repair_message_and_the_rewrite_request_for_a_failed_round_contain_the_hint()
    {
        var step = new PlanStep(1, "fix it", "detail", ["src/server.test.js"], "node --test", "standard", StepStatus.Running, null, 1, null, null);
        var plan = new PlanRecord("0123456789abcdef0123456789abcdef", "t", "Serve it", PlanStatus.Running, null, [], [], [], null, null,
            [step], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null);
        IReadOnlyList<string> hints = Select(AddressNotAvailable);

        string message = RepairMessages.Build(plan, step, new RepairSubject(AddressNotAvailable, 2, KnownHints: hints),
            new RoundComparison([], [], SameOutput: false, ChangedFiles: null));
        string rewrite = FileRewrite.Prompt(step, new RewriteFileSet([new RewriteFile("src/server.test.js", "x")], []), AddressNotAvailable, [],
            knownHints: hints);

        Assert.Contains(hints[0], message);
        Assert.Contains(hints[0], rewrite);
        Assert.DoesNotContain("0.0.0.0 (or ::)", RepairMessages.Build(plan, step, new RepairSubject(AddressNotAvailable, 2),
            new RoundComparison([], [], SameOutput: false, ChangedFiles: null)));
    }
}
