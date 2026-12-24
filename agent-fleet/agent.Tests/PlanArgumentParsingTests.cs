using System.Text.Json;

namespace AgentFleet.Tests;

public sealed class PlanArgumentParsingTests
{
    private static JsonElement Json(string json) => TestJson.Element(json);

    [Fact]
    public void Lists_are_accepted_as_arrays_or_text_and_placeholders_are_dropped()
    {
        Assert.Equal(["a", "b"], PlanArguments.ToStringList(Json("[\"a\",\" b \"]")));
        Assert.Equal(["one", "two", "three"], PlanArguments.ToStringList(Json("\"- one\\n2. two; three\"")));
        Assert.Empty(PlanArguments.ToStringList(Json("\"None\"")));
        Assert.Empty(PlanArguments.ToStringList(Json("[\"N/A\",\"\",\"none identified\"]")));
        Assert.Empty(PlanArguments.ToStringList(null));
        Assert.Empty(PlanArguments.ToStringList(Json("null")));
        Assert.Equal(["7"], PlanArguments.ToStringList(Json("[7]")));
    }

    [Fact]
    public void Steps_as_documented_objects_keep_every_field()
    {
        List<PlanStepInput> steps = PlanArguments.ToSteps(Json("""
            [{"title":"Add class","detail":"Write it","files":["a.js","b.js"],"verify":"node --test","tier":"heavy"}]
            """));

        PlanStepInput step = Assert.Single(steps);
        Assert.Equal("Add class", step.Title);
        Assert.Equal("Write it", step.Detail);
        Assert.Equal(["a.js", "b.js"], Assert.IsType<string[]>(step.Files));
        Assert.Equal("node --test", step.Verify);
        Assert.Equal("heavy", step.Tier);
    }

    [Fact]
    public void Steps_with_other_field_names_or_a_files_string_are_understood()
    {
        List<PlanStepInput> steps = PlanArguments.ToSteps(Json("""
            [{"name":"Wire it up","description":"Connect x to y","files":"a.cs, b.cs","verification":"dotnet build"}]
            """));

        PlanStepInput step = Assert.Single(steps);
        Assert.Equal("Wire it up", step.Title);
        Assert.Equal("Connect x to y", step.Detail);
        Assert.Equal(["a.cs", "b.cs"], Assert.IsType<string[]>(step.Files));
        Assert.Equal("dotnet build", step.Verify);
    }

    [Fact]
    public void Steps_as_strings_or_one_numbered_block_become_separate_steps()
    {
        List<PlanStepInput> fromArray = PlanArguments.ToSteps(Json("[\"First: do a thing\",\"Second thing\"]"));
        Assert.Equal(["First", "Second thing"], fromArray.Select(s => s.Title));
        Assert.Equal("First: do a thing", fromArray[0].Detail);

        List<PlanStepInput> fromText = PlanArguments.ToSteps(Json("\"1. Create the file\\n2. Run the tests\""));
        Assert.Equal(["Create the file", "Run the tests"], fromText.Select(s => s.Title));
    }

    // What the model sent for `steps` in a real run: the JSON array as one string.
    [Fact]
    public void Steps_sent_as_a_string_of_json_are_parsed_not_split_into_lines()
    {
        const string text = "[\n  {\n    \"title\": \"Create the module\",\n    \"detail\": \"Write ratelimit.js\",\n    \"files\": [\"ratelimit.js\"],\n    \"verify\": \"node -e \\\"require('./ratelimit')\\\"\",\n    \"tier\": \"standard\"\n  },\n  {\n    \"title\": \"Add tests\",\n    \"files\": [\"ratelimit.test.js\"],\n    \"verify\": \"node --test\"\n  }\n]";

        List<PlanStepInput> steps = PlanArguments.ToSteps(JsonSerializer.SerializeToElement(text));

        Assert.Equal(["Create the module", "Add tests"], steps.Select(step => step.Title));
        Assert.Equal("node --test", steps[1].Verify);
        Assert.Equal(["ratelimit.js"], Assert.IsType<string[]>(steps[0].Files));
    }

    [Fact]
    public void A_json_looking_string_that_does_not_parse_gives_no_steps_rather_than_garbage()
    {
        Assert.Empty(PlanArguments.ToSteps(JsonSerializer.SerializeToElement("[\n {\"title\": \"unterminated\"")));
    }

    [Fact]
    public void A_list_sent_as_a_string_of_json_is_parsed()
    {
        Assert.Equal(["a", "b"], PlanArguments.ToStringList(JsonSerializer.SerializeToElement("[\"a\", \"b\"]")));
    }

    [Fact]
    public void Unusable_entries_are_skipped_and_a_long_title_is_shortened()
    {
        List<PlanStepInput> steps = PlanArguments.ToSteps(Json("[123, null, {}, \"" + new string('x', 200) + "\"]"));

        PlanStepInput step = Assert.Single(steps);
        Assert.True(step.Title.Length <= 95);
        Assert.Equal(200, step.Detail.Length);
    }

    [Theory]
    [InlineData("2")]
    [InlineData("\"2\"")]
    public void A_step_keeps_its_own_retries_rescue_and_review(string retries)
    {
        PlanStepInput step = Assert.Single(PlanArguments.ToSteps(TestJson.Element(
            "[{\"title\":\"a\",\"retries\":" + retries + ",\"rescue\":\"worker-only\",\"review\":\"auto\"},{}]"))!);

        Assert.Equal((2, "worker-only", "auto"), (step.Retries, step.Rescue, step.Review));
    }
}
