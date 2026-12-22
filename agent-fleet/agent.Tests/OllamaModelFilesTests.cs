namespace AgentFleet.Tests;

/// <summary>
/// Telling whether a model that Ollama lists can really be loaded, from the manifest and the files in Ollama's model folder: a model
/// whose weights file is gone is found, a whole one is not, and a name or a manifest that cannot be trusted as a path says nothing.
/// Everything runs against a scratch folder made to look like Ollama's; the real folder is never read.
/// </summary>
public sealed class OllamaModelFilesTests : IDisposable
{
    private const string Weights = "application/vnd.ollama.image.model";
    private static readonly string WeightsDigest = Digest('a');
    private static readonly string TemplateDigest = Digest('b');
    private static readonly string ConfigDigest = Digest('c');

    private readonly ScratchFolder _models = new("fleet-ollama-models-", ScratchTeardown.Tolerant);

    public void Dispose() => _models.Dispose();

    private static string Digest(char fill) => "sha256:" + new string(fill, 64);

    // A model the way Ollama leaves it: its manifest under the host, namespace, name and tag, and each file it names as a blob.
    private void Install(string manifestRelative, bool weights = true, bool template = true, bool config = true, string? manifestText = null)
    {
        string manifest = $$"""
            {"schemaVersion":2,"mediaType":"application/vnd.docker.distribution.manifest.v2+json",
             "config":{"mediaType":"application/vnd.docker.container.image.v1+json","digest":"{{ConfigDigest}}","size":10},
             "layers":[{"mediaType":"{{Weights}}","digest":"{{WeightsDigest}}","size":100},
                       {"mediaType":"application/vnd.ollama.image.template","digest":"{{TemplateDigest}}","size":20}]}
            """;
        _models.WriteFile(Path.Combine("manifests", manifestRelative), manifestText ?? manifest);
        if (weights)
        {
            Blob(WeightsDigest);
        }

        if (template)
        {
            Blob(TemplateDigest);
        }

        if (config)
        {
            Blob(ConfigDigest);
        }
    }

    private void Blob(string digest) => _models.WriteFile(Path.Combine("blobs", digest.Replace(':', '-')), "x");

    private static string Manifest(string host, string space, string name, string tag) => Path.Combine(host, space, name, tag);

    [Fact]
    public void A_model_with_every_file_in_place_is_whole()
    {
        Install(Manifest("registry.ollama.ai", "library", "llama3.2", "latest"));

        IReadOnlyList<MissingModelFile>? missing = OllamaModelFiles.MissingFiles(_models, "llama3.2");

        Assert.NotNull(missing);
        Assert.Empty(missing);
    }

    [Fact]
    public void A_model_whose_weights_file_is_gone_is_found_and_the_weights_are_named()
    {
        Install(Manifest("registry.ollama.ai", "hub", "llama3.2", "latest"), weights: false);

        IReadOnlyList<MissingModelFile>? missing = OllamaModelFiles.MissingFiles(_models, "hub/llama3.2:latest");

        MissingModelFile only = Assert.Single(missing!);
        Assert.True(only.IsWeights);
        Assert.Equal(Weights, only.MediaType);
    }

    [Fact]
    public void A_model_that_lacks_only_a_smaller_file_is_found_but_not_as_missing_weights()
    {
        Install(Manifest("registry.ollama.ai", "library", "llama3.2", "latest"), template: false, config: false);

        IReadOnlyList<MissingModelFile>? missing = OllamaModelFiles.MissingFiles(_models, "llama3.2:latest");

        Assert.Equal(2, missing!.Count);
        Assert.DoesNotContain(missing, file => file.IsWeights);
    }

    [Theory]
    [InlineData("llama3.2", "registry.ollama.ai/library/llama3.2/latest")]
    [InlineData("llama3.2:3b", "registry.ollama.ai/library/llama3.2/3b")]
    [InlineData("hub/llama3.2:latest", "registry.ollama.ai/hub/llama3.2/latest")]
    [InlineData("hf.co/some-org/some-model:Q4_K_M", "hf.co/some-org/some-model/Q4_K_M")]
    [InlineData("  llama3.2  ", "registry.ollama.ai/library/llama3.2/latest")]
    public void A_name_leaves_out_what_ollama_fills_in_and_maps_to_its_manifest(string model, string expectedRelative)
    {
        string? path = OllamaModelFiles.ManifestPath(_models, model);

        Assert.Equal(Path.Combine(_models, "manifests", Path.Combine(expectedRelative.Split('/'))), path);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("..")]
    [InlineData("../outside")]
    [InlineData("a/../../b")]
    [InlineData("a/b/c/d")]
    [InlineData("name:..")]
    [InlineData("name:a/b")]
    [InlineData("C:\\outside\\model")]
    [InlineData("name:")]
    [InlineData("/name")]
    public void A_name_that_could_leave_the_folder_or_is_not_a_model_name_maps_to_no_path(string model) =>
        Assert.Null(OllamaModelFiles.ManifestPath(_models, model));

    [Fact]
    public void A_model_with_no_manifest_says_nothing()
    {
        Assert.Null(OllamaModelFiles.MissingFiles(_models, "not-installed"));
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("[]")]
    [InlineData("{\"layers\":\"nope\"}")]
    [InlineData("{\"layers\":[{\"digest\":\"sha256:short\"}]}")]
    [InlineData("{\"layers\":[{\"digest\":\"sha256:../../../../outside\"}]}")]
    [InlineData("{\"layers\":[{\"mediaType\":\"x\"}]}")]
    [InlineData("{}")]
    public void A_manifest_that_cannot_be_trusted_says_nothing_and_never_turns_a_digest_into_a_path(string text)
    {
        Install(Manifest("registry.ollama.ai", "library", "odd", "latest"), manifestText: text);

        Assert.Null(OllamaModelFiles.MissingFiles(_models, "odd"));
    }

    [Fact]
    public void A_folder_that_does_not_exist_says_nothing()
    {
        Assert.Null(OllamaModelFiles.MissingFiles(Path.Combine(_models, "nowhere"), "llama3.2"));
    }
}
