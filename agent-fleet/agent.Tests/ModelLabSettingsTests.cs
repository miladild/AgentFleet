using System.Text.Json;

namespace AgentFleet.Tests;

public sealed class ModelLabSettingsTests
{
    private static Dictionary<string, JsonElement> Parameters(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;

    [Theory]
    [InlineData("temperature", true)]
    [InlineData("top_p", true)]
    [InlineData("top_k", true)]
    [InlineData("min_p", true)]
    [InlineData("repeat_penalty", true)]
    [InlineData("seed", true)]
    [InlineData("stop", true)]
    [InlineData("num_predict", false)]
    [InlineData("num_ctx", false)]
    [InlineData("system", false)]
    public void Only_settings_Fleet_does_not_override_reach_plan_runs(string name, bool expected)
    {
        ModelLabSetting? setting = ModelLabSettings.Find(name);

        Assert.NotNull(setting);
        Assert.Equal(expected, setting.AffectsPlanRuns);
    }

    [Fact]
    public void Every_setting_has_a_plain_note_and_the_table_lists_the_ten_known_names()
    {
        Assert.Equal(
            ["temperature", "top_p", "top_k", "min_p", "repeat_penalty", "seed", "stop", "num_predict", "num_ctx", "system"],
            ModelLabSettings.All.Select(setting => setting.Name));
        Assert.All(ModelLabSettings.All, setting => Assert.False(string.IsNullOrWhiteSpace(setting.Note)));
    }

    [Fact]
    public void Valid_values_of_each_kind_are_accepted()
    {
        bool ok = ModelLabSettings.TryValidateParameters(
            Parameters("""{"temperature":0.2,"top_k":40,"stop":["</s>","\n\n"],"seed":7,"num_ctx":8192}"""), out string? error);

        Assert.True(ok, error);
        Assert.Null(error);
    }

    [Theory]
    [InlineData("""{"temperature":"hot"}""")]
    [InlineData("""{"temperature":3}""")]
    [InlineData("""{"top_p":-0.1}""")]
    [InlineData("""{"top_k":1.5}""")]
    [InlineData("""{"top_k":5000}""")]
    [InlineData("""{"stop":"</s>"}""")]
    [InlineData("""{"stop":[""]}""")]
    [InlineData("""{"system":"Be brief."}""")]
    [InlineData("""{"not_a_setting":1}""")]
    public void Invalid_parameters_are_refused(string json)
    {
        bool ok = ModelLabSettings.TryValidateParameters(Parameters(json), out string? error);

        Assert.False(ok);
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Fact]
    public void Parameter_text_gives_single_values_as_text_and_repeated_names_as_lists()
    {
        Dictionary<string, object> parsed = ModelLabOllama.ParseParameterText("temperature 0.7\nstop \"<|im_start|>\"\nstop \"<|im_end|>\"\n\nnum_ctx 4096");

        Assert.Equal("0.7", parsed["temperature"]);
        Assert.Equal("4096", parsed["num_ctx"]);
        Assert.Equal(["<|im_start|>", "<|im_end|>"], (string[])parsed["stop"]);
    }
}
