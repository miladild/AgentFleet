namespace AgentFleet.Tests;

/// <summary>
/// What the setup checklist says about a machine that runs on Magnitude or Junie Local: it never talks about Ollama or offers an
/// Ollama download for one, and a server that refuses the key is told apart from one that does not answer or lacks the model.
/// </summary>
public sealed class SetupEngineCheckTests
{
    private const string JunieAddress = "http://127.0.0.1:19239/v1";
    private const string MagnitudeAddress = "http://127.0.0.1:10100/inference/v1";

    private static FleetNodeDefinition Node(string? api, string address) =>
        new("fast", new Uri(address), "model-a", "worker", FleetTiers.Standard, false, false, Api: api);

    private static NodeHealthSnapshot Failed(string failure) =>
        new("fast", "model-a", true, failure != "unreachable", false, DateTimeOffset.UtcNow, failure);

    private static SetupCheck Check(FleetNodeDefinition node, string failure, bool ollamaUp = true) =>
        FleetSetupService.NodeCheck(node, Failed(failure), ollamaUp, FleetSetupService.Hub(Array.Empty<string>()));

    [Theory]
    [InlineData("junie", JunieAddress, "Junie Local")]
    [InlineData("magnitude", MagnitudeAddress, "Magnitude")]
    public void A_machine_whose_server_refuses_the_key_is_told_how_to_give_it_and_nothing_about_ollama(string api, string address, string engine)
    {
        SetupCheck check = Check(Node(api, address), "unauthorized");

        Assert.Equal(SetupCheckStatus.Fail, check.Status);
        Assert.Equal($"fast: {engine} on this computer refused the key", check.Title);
        Assert.Equal(NodeApi.KeyAdvice(api), check.Fix);
        Assert.DoesNotContain("Ollama", check.Title + check.Detail + check.Fix, StringComparison.Ordinal);
        Assert.Null(check.Action);
    }

    [Theory]
    [InlineData("junie", JunieAddress, "Junie Local")]
    [InlineData("magnitude", MagnitudeAddress, "Magnitude")]
    public void A_machine_whose_server_does_not_list_its_model_is_told_to_pick_another_and_is_offered_no_download(string api, string address, string engine)
    {
        SetupCheck check = Check(Node(api, address), "model_missing");

        Assert.Equal(SetupCheckStatus.Fail, check.Status);
        Assert.Equal($"fast: {engine} does not list model-a", check.Title);
        Assert.Null(check.Action);
        Assert.Null(check.Command);
        Assert.DoesNotContain("Ollama", check.Title + check.Detail + check.Fix, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("junie", JunieAddress, "Junie Local")]
    [InlineData("magnitude", MagnitudeAddress, "Magnitude")]
    public void A_machine_whose_server_does_not_answer_is_told_which_server_it_is(string api, string address, string engine)
    {
        SetupCheck check = Check(Node(api, address), "unreachable", ollamaUp: true);

        Assert.Equal(SetupCheckStatus.Fail, check.Status);
        Assert.Equal($"fast: {engine} on this computer is not answering", check.Title);
        Assert.DoesNotContain("Ollama", check.Title + check.Detail + check.Fix, StringComparison.Ordinal);
    }

    [Fact]
    public void An_ollama_machine_is_still_told_about_ollama_and_offered_the_download()
    {
        SetupCheck missing = Check(Node(null, "http://127.0.0.1:11434/v1"), "model_missing");
        SetupCheck silent = Check(Node(null, "http://127.0.0.1:11434/v1"), "unreachable");

        Assert.Equal("fast: model-a is not downloaded yet", missing.Title);
        Assert.Equal("pull", missing.Action?.Kind);
        Assert.Equal("fast: Ollama on this computer is not answering", silent.Title);
    }
}
