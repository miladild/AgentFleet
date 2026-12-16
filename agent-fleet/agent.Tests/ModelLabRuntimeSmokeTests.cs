using System.Text.Json;

namespace AgentFleet.Tests;

public sealed class ModelLabRuntimeSmokeTests
{
    private static readonly SmokeReport Good = new("done", "responses-only", "/job/gguf/model-q8_0.gguf", null);

    [Fact]
    public void A_good_run_with_a_non_empty_GGUF_passes()
    {
        Assert.Null(ModelLabRuntimeSmoke.FailureOf(0, Good, 2048));
    }

    [Fact]
    public void The_test_fails_on_a_nonzero_exit_code_and_names_the_runner_error()
    {
        string? failure = ModelLabRuntimeSmoke.FailureOf(1, Good with { Error = "CUDA out of memory" }, 2048);

        Assert.Equal("The test run ended with exit code 1. CUDA out of memory", failure);
    }

    [Fact]
    public void The_test_fails_when_the_run_did_not_reach_the_done_stage()
    {
        Assert.Equal("The test run ended at stage failed.", ModelLabRuntimeSmoke.FailureOf(0, Good with { Stage = "failed" }, 2048));
        Assert.Equal("The test run ended at stage unknown.", ModelLabRuntimeSmoke.FailureOf(0, SmokeReport.Empty, 2048));
    }

    [Fact]
    public void The_test_fails_when_the_loss_covers_the_whole_text()
    {
        Assert.Contains("whole text", ModelLabRuntimeSmoke.FailureOf(0, Good with { LossMasking = "full-text" }, 2048));
        Assert.Contains("not reported", ModelLabRuntimeSmoke.FailureOf(0, Good with { LossMasking = null }, 2048));
    }

    [Fact]
    public void The_test_fails_without_a_GGUF_file_or_with_an_empty_one()
    {
        Assert.Equal("The test run made no GGUF file.", ModelLabRuntimeSmoke.FailureOf(0, Good with { GgufPath = null }, 2048));
        Assert.Equal("The GGUF file from the test run is empty or missing.", ModelLabRuntimeSmoke.FailureOf(0, Good, 0));
        Assert.Equal("The GGUF file from the test run is empty or missing.", ModelLabRuntimeSmoke.FailureOf(0, Good, null));
    }

    [Fact]
    public void The_dataset_has_eight_chat_examples_one_per_line()
    {
        string[] lines = ModelLabRuntimeSmoke.Dataset().Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(ModelLabRuntimeSmoke.Examples, lines.Length);
        foreach (string line in lines)
        {
            using JsonDocument document = JsonDocument.Parse(line);
            Assert.Equal(2, document.RootElement.GetProperty("messages").GetArrayLength());
        }
    }

    [Fact]
    public void The_status_file_is_read_for_the_fields_the_test_checks()
    {
        SmokeReport report = SmokeReport.Parse("""{"stage":"done","lossMasking":"responses-only","ggufPath":"/x/m.gguf","error":null,"step":3}""");

        Assert.Equal(new SmokeReport("done", "responses-only", "/x/m.gguf", null), report);
    }
}
