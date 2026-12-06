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

    [Theory]
    [InlineData("ReferenceError: describe is not defined")]
    [InlineData("ReferenceError: it is not defined")]
    [InlineData("ReferenceError: test is not defined")]
    [InlineData("ReferenceError: expect is not defined")]
    [InlineData("ReferenceError: beforeEach is not defined")]
    public void A_test_function_that_is_not_defined_points_to_the_node_test_runner(string output)
    {
        string hint = Assert.Single(KnownFailureHints.Select(output, new Dictionary<string, int>(), nodeTestRunner: true));

        Assert.Contains("node:test", hint, StringComparison.Ordinal);
        Assert.Contains("Do not install jest", hint, StringComparison.Ordinal);
        Assert.Empty(Select(output));
    }

    [Theory]
    [InlineData("""{ "devDependencies": { "jest": "^29.0.0" }, "scripts": { "test": "node --test" } }""", false)]
    [InlineData("""{ "devDependencies": { "@types/jest": "^29.0.0" } }""", false)]
    [InlineData("""{ "devDependencies": { "vitest": "^2.0.0" } }""", false)]
    [InlineData("""{ "scripts": { "test": "mocha test" } }""", false)]
    [InlineData("""{ "devDependencies": { "tsx": "^4.0.0" } }""", true)]
    public void The_node_runner_is_told_from_the_package_file_and_the_check_command(string package, bool nodeRunner)
    {
        string folder = Directory.CreateTempSubdirectory("runner-kind").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "package.json"), package);

            Assert.Equal(nodeRunner, TestRunnerKind.UsesNodeRunner(folder, "node --import tsx --test test/a.test.ts"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("node --test", true)]
    [InlineData("node --import tsx --test test/a.test.ts", true)]
    [InlineData("npm test", false)]
    [InlineData("npx jest", false)]
    [InlineData(null, false)]
    public void Without_a_package_file_only_the_check_command_decides(string? command, bool nodeRunner)
    {
        Assert.Equal(nodeRunner, TestRunnerKind.UsesNodeRunner(null, command));
    }

    [Theory]
    [InlineData("SyntaxError: The requested module 'node:test' does not provide an export named 'expect'")]
    [InlineData("SyntaxError: The requested module 'node:test' does not provide an export named 'beforeEach'")]
    [InlineData("SyntaxError: The requested module 'node:test' does not provide an export named 'jest'")]
    [InlineData("Error: Cannot find module 'chai'")]
    [InlineData("Error [ERR_MODULE_NOT_FOUND]: Cannot find package 'vitest' imported from /w/test/a.test.js")]
    [InlineData("Error: Cannot find module '@jest/globals'")]
    public void A_missing_node_test_export_or_test_library_points_to_node_assert(string output)
    {
        IReadOnlyList<string> hints = KnownFailureHints.Select(output, new Dictionary<string, int>(), nodeTestRunner: true);

        Assert.Contains("node:assert/strict", hints[0], StringComparison.Ordinal);
        Assert.Contains("Do not install chai", hints[0], StringComparison.Ordinal);
        Assert.DoesNotContain(KnownFailureHints.Select(output, new Dictionary<string, int>()), text => text.Contains("node:assert/strict", StringComparison.Ordinal));
    }

    [Fact]
    public void An_unrelated_syntax_error_gets_no_node_test_import_hint()
    {
        Assert.Empty(KnownFailureHints.Select("SyntaxError: Unexpected token '}'", new Dictionary<string, int>(), nodeTestRunner: true));
        Assert.Empty(KnownFailureHints.Select("SyntaxError: The requested module './store.js' does not provide an export named 'x'",
            new Dictionary<string, int>(), nodeTestRunner: true));
    }

    [Fact]
    public void An_unrelated_name_that_is_not_defined_gets_no_test_framework_hint()
    {
        Assert.Empty(KnownFailureHints.Select("ReferenceError: config is not defined", new Dictionary<string, int>(), nodeTestRunner: true));
    }

    [Fact]
    public void The_compiler_advice_to_install_jest_types_is_replaced_by_the_node_test_advice()
    {
        const string Line = "test/a.test.ts(3,1): error TS2582: Cannot find name 'describe'. Do you need to install type definitions for a test runner? " +
                            "Try `npm i --save-dev @types/jest` or `npm i --save-dev @types/mocha`.";

        string original = string.Join('\n', TypecheckAdvisor.TypecheckErrorLines(Line, _ => true));
        string advised = string.Join('\n', TypecheckAdvisor.TypecheckErrorLines(Line, _ => true, nodeTestRunner: true));

        Assert.Contains("@types/jest", original, StringComparison.Ordinal);
        Assert.DoesNotContain("node:test", original, StringComparison.Ordinal);
        Assert.Contains("Cannot find name 'describe'.", advised, StringComparison.Ordinal);
        Assert.DoesNotContain("@types/jest", advised, StringComparison.Ordinal);
        Assert.Contains("node:test", advised, StringComparison.Ordinal);
        Assert.Equal("test/a.test.ts(1,1): error TS2304: Cannot find name 'x'.",
            TypecheckAdvisor.WithoutTestRunnerTypesAdvice("test/a.test.ts(1,1): error TS2304: Cannot find name 'x'."));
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
