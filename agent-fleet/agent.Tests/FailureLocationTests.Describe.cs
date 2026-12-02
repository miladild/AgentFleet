namespace AgentFleet.Tests;

public sealed partial class FailureLocationTests
{
    [Fact]
    public void A_node_stack_frame_from_another_machine_is_found_by_the_tail_of_its_path()
    {
        string output = "TypeError: Cannot read properties of undefined (reading 'split')\n" +
                        "    at validate (C:\\FleetData\\Workspaces\\agentfleet\\plans\\abc\\worker-a\\project\\src\\semver.js:4:28)\n" +
                        "    at Test.runInAsyncScope (node:async_hooks:227:14)";

        string? where = FailureLocation.Describe(output, _root);

        Assert.NotNull(where);
        Assert.Contains("- src/semver.js line 4: const ids = prerelease.split('.');", where);
        Assert.DoesNotContain("async_hooks", where);
    }

    [Fact]
    public void The_assertion_a_test_failed_on_is_shown_with_its_test_and_the_frames_after_it()
    {
        string output = "AssertionError: Missing expected exception (RangeError).\n" +
                        "      at TestContext.<anonymous> (C:\\x\\project\\test\\lru.test.js:4:14)\n" +
                        "      at validate (/home/runner/work/project/src/semver.js:3:20)\n" +
                        "      at validate (/home/runner/work/project/src/semver.js:4:28)";

        string? where = FailureLocation.Describe(output, _root);

        Assert.Equal(
            "Where it failed (each failing test as written, or the source line a stack frame names):\n" +
            "- test/lru.test.js lines 3-4 (the failing test as written):\n" +
            "  3: test('a', () => {\n" +
            "  4:   assert.throws(() => new LruCache({ maxSize: 1 }), RangeError);\n" +
            "- src/semver.js line 3: const prerelease = v.split('-')[1];\n" +
            "- src/semver.js line 4: const ids = prerelease.split('.');\n" +
            "The inputs and comments in these tests are the rules the code has to meet.",
            where?.Replace("\r\n", "\n"));
    }

    [Theory]
    [InlineData("  File \"/work/project/src/semver.js\", line 4, in validate")]
    [InlineData("   at Semver.Validate(String v) in C:\\build\\project\\src\\semver.js:line 4")]
    [InlineData("src/semver.js:4: TypeError")]
    public void Python_dotnet_and_short_forms_are_read_too(string frame)
    {
        Assert.Contains("src/semver.js line 4", FailureLocation.Describe(frame, _root));
    }

    [Theory]
    [InlineData("at x (C:\\w\\project\\node_modules\\dep\\index.js:1:1)")] // a dependency is not the project
    [InlineData("at x (node:internal/test_runner/test:1306:25)")]
    [InlineData("at x (C:\\w\\project\\src\\missing.js:3:1)")] // not a file of the project
    [InlineData("at x (C:\\w\\project\\src\\semver.js:99:1)")] // past the end of the file
    [InlineData("at x (..\\..\\outside.js:3:1)")] // never outside the project
    [InlineData("ok in 12:34:56 on localhost:3000")]
    [InlineData("")]
    public void Nothing_is_said_when_the_output_names_no_line_of_the_project(string output)
    {
        Assert.Null(FailureLocation.Describe(output, _root));
    }

    [Fact]
    public void No_project_folder_means_nothing_is_said()
    {
        Assert.Null(FailureLocation.Describe("at x (src/semver.js:4:1)", null));
        Assert.Null(FailureLocation.Describe("at x (src/semver.js:4:1)", Path.Combine(_root, "does-not-exist")));
    }

    [Fact]
    public void A_long_source_line_is_cut()
    {
        File.WriteAllText(Path.Combine(_root, "src", "wide.js"), new string('x', 500));

        string? where = FailureLocation.Describe("at f (src/wide.js:1:1)", _root);

        Assert.EndsWith(" ...", where);
        Assert.Contains(new string('x', 200) + " ...", where);
        Assert.DoesNotContain(new string('x', 201), where);
    }
}
