using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace AgentFleet.Tests;

public sealed class ModelLabDatasetEndpointTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "model-lab-datasets-" + Guid.NewGuid().ToString("N"));
    private readonly Dictionary<string, SessionRecord> _chats = new(StringComparer.Ordinal);

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private const string Pair = """{"messages":[{"role":"user","content":"Summarise the run."},{"role":"assistant","content":"Done."}]}""";

    private async Task<IHost> StartAsync(ModelLabDatasetService? service = null)
    {
        Directory.CreateDirectory(_folder);
        service ??= new ModelLabDatasetService(
            new ModelLabDatasetStore(Path.Combine(_folder, "datasets.json"), Path.Combine(_folder, "datasets")),
            id => _chats.GetValueOrDefault(id));
        return await new HostBuilder()
            .ConfigureWebHost(web => web
                .UseTestServer()
                .ConfigureServices(services => services.AddRouting())
                .Configure(app =>
                {
                    RequestGuard.Use(app, []);
                    app.UseRouting();
                    app.UseEndpoints(endpoints => ModelLabDatasetEndpoints.Map(endpoints, service));
                }))
            .StartAsync();
    }

    private static StringContent Json(string body) => new(body, Encoding.UTF8, "application/json");

    private static string Escaped(string text) => JsonSerializer.Serialize(text);

    private void AddChat(string id, string title, string messagesJson) =>
        _chats[id] = new SessionRecord(id, title, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, JsonDocument.Parse(messagesJson).RootElement.Clone());

    [Fact]
    public async Task Preview_lists_file_and_chat_examples_and_saves_nothing()
    {
        AddChat("chat-1", "Sync planning", """[{"role":"user","content":"Plan it."},{"role":"assistant","content":"Planned."}]""");
        using IHost host = await StartAsync();
        HttpClient client = host.GetTestClient();

        HttpResponseMessage response = await client.PostAsync("/api/model-lab/datasets/preview",
            Json($$"""{"jsonl":{{Escaped(Pair + "\n" + "broken")}},"chatIds":["chat-1"]}"""));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        JsonElement examples = body.RootElement.GetProperty("examples");
        Assert.Equal(2, examples.GetArrayLength());
        Assert.Equal("file", examples[0].GetProperty("source").GetString());
        Assert.Equal("chat", examples[1].GetProperty("source").GetString());
        Assert.Equal("Sync planning", examples[1].GetProperty("chatTitle").GetString());
        Assert.Equal(2, body.RootElement.GetProperty("errors")[0].GetProperty("line").GetInt32());
        Assert.False(Directory.Exists(Path.Combine(_folder, "datasets")) && Directory.GetFiles(Path.Combine(_folder, "datasets")).Length > 0);
        Assert.False(File.Exists(Path.Combine(_folder, "datasets.json")));
    }

    [Fact]
    public async Task A_picked_chat_without_both_turns_is_reported_and_a_missing_chat_too()
    {
        AddChat("chat-2", "One-sided", """[{"role":"user","content":"Hello?"}]""");
        using IHost host = await StartAsync();

        HttpResponseMessage response = await host.GetTestClient().PostAsync("/api/model-lab/datasets/preview",
            Json("""{"jsonl":null,"chatIds":["chat-2","gone"]}"""));

        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Empty(body.RootElement.GetProperty("examples").EnumerateArray());
        Assert.Equal(2, body.RootElement.GetProperty("errors").GetArrayLength());
    }

    [Fact]
    public async Task A_flagged_example_is_left_out_of_a_save_unless_it_is_included()
    {
        string secret = """{"messages":[{"role":"user","content":"my key is """ + "sk-" + """test0123456789abcdefghij"},{"role":"assistant","content":"noted"}]}""";
        using IHost host = await StartAsync();
        HttpClient client = host.GetTestClient();
        string jsonl = Escaped(Pair + "\n" + secret);

        HttpResponseMessage preview = await client.PostAsync("/api/model-lab/datasets/preview", Json($$"""{"jsonl":{{jsonl}},"chatIds":[]}"""));
        using JsonDocument previewBody = JsonDocument.Parse(await preview.Content.ReadAsStringAsync());
        Assert.Equal("secret", previewBody.RootElement.GetProperty("examples")[1].GetProperty("flags")[0].GetString());

        HttpResponseMessage saved = await client.PostAsync("/api/model-lab/datasets", Json($$"""{"name":"plain","jsonl":{{jsonl}},"chatIds":[],"excluded":[],"includeFlagged":[]}"""));
        Assert.Equal(HttpStatusCode.Created, saved.StatusCode);
        using JsonDocument record = JsonDocument.Parse(await saved.Content.ReadAsStringAsync());
        Assert.Equal(1, record.RootElement.GetProperty("examples").GetInt32());

        HttpResponseMessage withFlagged = await client.PostAsync("/api/model-lab/datasets", Json($$"""{"name":"with","jsonl":{{jsonl}},"chatIds":[],"excluded":[],"includeFlagged":[1]}"""));
        using JsonDocument both = JsonDocument.Parse(await withFlagged.Content.ReadAsStringAsync());
        Assert.Equal(2, both.RootElement.GetProperty("examples").GetInt32());
    }

    [Fact]
    public async Task Save_applies_exclusions_writes_the_file_and_lists_and_deletes_it()
    {
        using IHost host = await StartAsync();
        HttpClient client = host.GetTestClient();
        string jsonl = Escaped(Pair + "\n" + Pair.Replace("Done.", "Second."));

        HttpResponseMessage saved = await client.PostAsync("/api/model-lab/datasets", Json($$"""{"name":"  Runs  ","jsonl":{{jsonl}},"chatIds":[],"excluded":[0]}"""));
        Assert.Equal(HttpStatusCode.Created, saved.StatusCode);
        using JsonDocument record = JsonDocument.Parse(await saved.Content.ReadAsStringAsync());
        string id = record.RootElement.GetProperty("id").GetString()!;
        Assert.Equal("Runs", record.RootElement.GetProperty("name").GetString());
        Assert.Equal(1, record.RootElement.GetProperty("examples").GetInt32());

        var store = new ModelLabDatasetStore(Path.Combine(_folder, "datasets.json"), Path.Combine(_folder, "datasets"));
        string path = store.FilePathOf(id)!;
        Assert.True(Path.IsPathFullyQualified(path));
        string[] lines = File.ReadAllLines(path);
        Assert.Single(lines);
        Assert.Contains("Second.", lines[0]);

        using JsonDocument list = JsonDocument.Parse(await client.GetStringAsync("/api/model-lab/datasets"));
        Assert.Equal(id, list.RootElement.GetProperty("datasets")[0].GetProperty("id").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/model-lab/datasets/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"/api/model-lab/datasets/{id}")).StatusCode);
        Assert.False(File.Exists(path));
        Assert.Null(store.FilePathOf(id));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task A_name_outside_the_limit_is_refused(string name)
    {
        using IHost host = await StartAsync();

        HttpResponseMessage response = await host.GetTestClient().PostAsync("/api/model-lab/datasets",
            Json($$"""{"name":{{Escaped(name)}},"jsonl":{{Escaped(Pair)}},"chatIds":[]}"""));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_name_longer_than_60_characters_is_refused()
    {
        using IHost host = await StartAsync();
        string name = new('n', 61);

        HttpResponseMessage response = await host.GetTestClient().PostAsync("/api/model-lab/datasets",
            Json($$"""{"name":{{Escaped(name)}},"jsonl":{{Escaped(Pair)}},"chatIds":[]}"""));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_save_with_problems_in_the_input_is_refused_and_a_save_with_nothing_left_is_refused()
    {
        using IHost host = await StartAsync();
        HttpClient client = host.GetTestClient();

        HttpResponseMessage withProblem = await client.PostAsync("/api/model-lab/datasets",
            Json($$"""{"name":"bad","jsonl":{{Escaped(Pair + "\nnot json")}},"chatIds":[]}"""));
        HttpResponseMessage nothingLeft = await client.PostAsync("/api/model-lab/datasets",
            Json($$"""{"name":"empty","jsonl":{{Escaped(Pair)}},"chatIds":[],"excluded":[0]}"""));

        Assert.Equal(HttpStatusCode.BadRequest, withProblem.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, nothingLeft.StatusCode);
    }

    [Fact]
    public async Task An_input_over_the_file_limit_answers_413()
    {
        using IHost host = await StartAsync();
        string big = new string('a', ModelLabDatasetParser.MaxInputBytes + 1);

        HttpResponseMessage response = await host.GetTestClient().PostAsync("/api/model-lab/datasets/preview",
            Json($$"""{"jsonl":{{Escaped(big)}},"chatIds":[]}"""));

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.False(string.IsNullOrEmpty(body.RootElement.GetProperty("error").GetString()));
    }

    [Fact]
    public async Task A_preview_with_nothing_to_read_is_refused()
    {
        using IHost host = await StartAsync();

        HttpResponseMessage response = await host.GetTestClient().PostAsync("/api/model-lab/datasets/preview", Json("""{"jsonl":"  ","chatIds":[]}"""));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task The_lengths_count_four_characters_of_message_text_as_one_token_for_each_example_in_order()
    {
        using IHost host = await StartAsync();
        HttpClient client = host.GetTestClient();
        string jsonl = """
            {"messages":[{"role":"user","content":"1234"},{"role":"assistant","content":"5678"}]}
            {"messages":[{"role":"user","content":"\"é\"\n"},{"role":"assistant","content":"x"}]}
            """;
        HttpResponseMessage saved = await client.PostAsync("/api/model-lab/datasets", Json($$"""{"name":"Two","jsonl":{{Escaped(jsonl)}},"chatIds":[]}"""));
        using JsonDocument dataset = JsonDocument.Parse(await saved.Content.ReadAsStringAsync());
        string id = dataset.RootElement.GetProperty("id").GetString()!;

        string body = await client.GetStringAsync($"/api/model-lab/datasets/{id}/lengths");

        Assert.Equal("""{"approximate":true,"lengths":[2,2]}""", body);
    }

    [Theory]
    [InlineData("0123456789abcdef0123456789abcdef")]
    [InlineData("not-an-id")]
    public async Task The_lengths_of_an_unknown_dataset_answer_404(string id)
    {
        using IHost host = await StartAsync();

        HttpResponseMessage response = await host.GetTestClient().GetAsync($"/api/model-lab/datasets/{id}/lengths");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("error", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task The_lengths_of_a_dataset_whose_file_is_gone_answer_404()
    {
        using IHost host = await StartAsync();
        HttpClient client = host.GetTestClient();
        HttpResponseMessage saved = await client.PostAsync("/api/model-lab/datasets", Json($$"""{"name":"Gone","jsonl":{{Escaped(Pair)}},"chatIds":[]}"""));
        using JsonDocument dataset = JsonDocument.Parse(await saved.Content.ReadAsStringAsync());
        string id = dataset.RootElement.GetProperty("id").GetString()!;
        File.Delete(Path.Combine(_folder, "datasets", id + ".jsonl"));

        HttpResponseMessage response = await client.GetAsync($"/api/model-lab/datasets/{id}/lengths");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
