using System.Text.Json;

namespace AgentFleet.Tests;

/// <summary>The parts of the training datasets that need no HTTP: the secret screen, the line reader and the chat reader.</summary>
public sealed class ModelLabDatasetTests
{
    // Secret-shaped values are built by concatenation, and each is fake, so no scanner trips on the source.
    private static string Key(string prefix, string body) => prefix + body;

    [Theory]
    [InlineData("-----BEGIN " + "RSA PRIVATE KEY-----")]
    [InlineData("token " + "sk-" + "test0123456789abcdefghij")]
    [InlineData("use " + "ghp_" + "test0123456789abcdefghij")]
    [InlineData("slack " + "xox" + "b-0123456789-test")]
    [InlineData("aws " + "AKIA" + "TESTTESTTESTTEST")]
    [InlineData("maps " + "AIza" + "testtesttesttesttesttesttesttestabc")]
    [InlineData("hub " + "hf_" + "test0123456789abcdefghij")]
    [InlineData("jwt eyJhbGciOi" + "test.eyJzdWIiOi" + "test.signaturepart")]
    [InlineData("password=" + "hunter22")]
    [InlineData("Authorization: Bearer " + "abcdefghijklmnop1234")]
    public void Text_with_a_key_token_or_password_shape_is_flagged(string text)
    {
        Assert.True(ModelLabSecretScanner.LooksLikeSecret(text));
    }

    [Theory]
    [InlineData("Plan the refactor of the sessions list.")]
    [InlineData("The task-runner keeps its state in a folder.")]
    [InlineData("Use the bearer of bad news sparingly.")]
    [InlineData("")]
    public void Ordinary_text_is_not_flagged(string text)
    {
        Assert.False(ModelLabSecretScanner.LooksLikeSecret(text));
    }

    [Fact]
    public void A_file_line_becomes_an_example_and_a_bad_line_is_reported_with_its_number()
    {
        string jsonl = string.Join("\n",
            """{"messages":[{"role":"user","content":"hi"},{"role":"assistant","content":"hello"}]}""",
            "",
            "not json",
            """{"messages":[{"role":"user","content":"only a question"}]}""",
            """{"messages":[{"role":"user","content":"x"},{"role":"bot","content":"y"}]}""",
            """{"messages":[{"role":"user","content":"a"},{"role":"assistant","content":"b"}],"extra":1}""");

        (List<DatasetMessage[]> examples, List<DatasetLineError> errors) = ModelLabDatasetParser.ParseFile(jsonl);

        Assert.Equal(2, examples.Count);
        Assert.Equal(new List<int?> { 3, 4, 5 }, errors.Select(error => error.Line).ToList());
        Assert.Equal("assistant", examples[0][1].Role);
        Assert.Equal("""{"messages":[{"role":"user","content":"a"},{"role":"assistant","content":"b"}]}""", ModelLabDatasetParser.ToLine(examples[1]));
    }

    [Fact]
    public void A_file_line_needs_text_content_for_each_message()
    {
        (_, List<DatasetLineError> errors) = ModelLabDatasetParser.ParseFile(
            """{"messages":[{"role":"user","content":5},{"role":"assistant","content":"ok"}]}""");

        Assert.Single(errors);
        Assert.Equal("Message 1 needs text content.", errors[0].Message);
    }

    [Fact]
    public void A_chat_keeps_only_user_and_assistant_text_and_skips_tools_and_reasoning()
    {
        SessionRecord chat = Chat(
            """
            [
              {"id":"1","role":"user","content":"Plan the sync."},
              {"id":"2","role":"reasoning","content":"private thinking"},
              {"id":"3","role":"assistant","content":[{"type":"reasoning","text":"hidden"},{"type":"text","text":"Here is the plan."}],"toolCalls":[]},
              {"id":"4","role":"tool","content":"file contents"},
              {"id":"5","role":"assistant","content":"   "}
            ]
            """);

        DatasetMessage[]? example = ModelLabDatasetParser.ChatExample(chat);

        Assert.NotNull(example);
        Assert.Equal(["user", "assistant"], example.Select(message => message.Role).ToArray());
        Assert.Equal("Here is the plan.", example[1].Content);
    }

    [Fact]
    public void A_chat_without_both_turns_is_not_an_example()
    {
        SessionRecord chat = Chat("""[{"id":"1","role":"user","content":"Anyone there?"}]""");

        Assert.Null(ModelLabDatasetParser.ChatExample(chat));
    }

    private static SessionRecord Chat(string messagesJson) => new(
        "chat-1",
        "Sync planning",
        DateTimeOffset.UtcNow,
        DateTimeOffset.UtcNow,
        JsonDocument.Parse(messagesJson).RootElement.Clone());
}
