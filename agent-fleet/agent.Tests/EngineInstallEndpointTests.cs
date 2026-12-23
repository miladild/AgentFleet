using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

public sealed class EngineInstallEndpointTests
{
    private const string Install = """{"machine":"worker","engine":"ollama","action":"install"}""";

    private readonly EngineInstallFixture _fixture = new();

    private async Task<IHost> StartAsync(string? caller = "127.0.0.1") =>
        await new HostBuilder()
            .ConfigureWebHost(web => web
                .UseTestServer()
                .ConfigureServices(services => services.AddRouting())
                .Configure(app =>
                {
                    app.Use((context, next) =>
                    {
                        context.Connection.RemoteIpAddress = caller is null ? null : IPAddress.Parse(caller);
                        return next(context);
                    });
                    RequestGuard.Use(app, []);
                    app.UseRouting();
                    app.UseEndpoints(endpoints => EngineInstallEndpoints.Map(endpoints, _fixture.Service, NullLogger.Instance));
                }))
            .StartAsync();

    private static StringContent Json(string body) => new(body, Encoding.UTF8, "application/json");

    private static string[] Names(JsonElement element) => [.. element.EnumerateObject().Select(property => property.Name)];

    [Fact]
    public async Task The_list_has_the_agreed_fields()
    {
        using IHost host = await StartAsync("192.0.2.50");

        JsonElement machine = (await host.GetTestClient().GetFromJsonAsync<JsonElement>("/api/engines")).GetProperty("machines")[0];

        Assert.Equal(["name", "os", "installsEnabled", "engines"], Names(machine));
        Assert.Equal(["strata", "magnitude", "ollama", "junie"], machine.GetProperty("engines").EnumerateArray().Select(engine => engine.GetProperty("id").GetString()));
        Assert.Equal(["id", "label", "state", "version", "fit", "reason", "canInstall", "canUninstall", "manualSteps"], Names(machine.GetProperty("engines")[0]));
    }

    [Fact]
    public async Task A_confirmed_install_is_accepted_and_followed_as_a_job()
    {
        using IHost host = await StartAsync();
        HttpClient client = host.GetTestClient();

        JsonElement confirmation = await (await client.PostAsync("/api/engines/confirm", Json(Install))).Content.ReadFromJsonAsync<JsonElement>();
        HttpResponseMessage started = await client.PostAsJsonAsync(
            "/api/engines/jobs", new { machine = "worker", engine = "ollama", action = "install", token = confirmation.GetProperty("token").GetString() });
        string id = (await started.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        await _fixture.EndOfAsync(id);
        JsonElement job = (await client.GetFromJsonAsync<JsonElement>("/api/engines/jobs")).GetProperty("jobs")[0];
        HttpResponseMessage cancel = await client.PostAsync($"/api/engines/jobs/{id}/cancel", null);

        Assert.Equal(["token", "expiresAtUtc"], Names(confirmation));
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        Assert.Equal(["id", "machine", "engine", "action", "state", "stage", "doneBytes", "totalBytes", "message"], Names(job));
        Assert.Equal("done", job.GetProperty("state").GetString());
        Assert.Equal(HttpStatusCode.Accepted, cancel.StatusCode);
    }

    [Theory]
    [InlineData("""{"machine":"worker","engine":"ollama","action":"install","url":"https://example.invalid/x"}""")]
    [InlineData("""{"machine":"worker","engine":"ollama","action":"install","version":"1.0.0"}""")]
    [InlineData("""{"machine":7}""")]
    [InlineData("not json")]
    [InlineData("null")]
    public async Task A_body_with_anything_else_in_it_is_a_400(string body)
    {
        using IHost host = await StartAsync();

        HttpResponseMessage response = await host.GetTestClient().PostAsync("/api/engines/confirm", Json(body));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(["error"], Names(await response.Content.ReadFromJsonAsync<JsonElement>()));
    }

    [Theory]
    [InlineData("192.0.2.50", null)]
    [InlineData(null, null)]
    [InlineData("127.0.0.1", "192.0.2.50")]
    [InlineData("127.0.0.1", "127.0.0.1, 192.0.2.50")]
    [InlineData("127.0.0.1", "unknown")]
    public async Task Another_computer_cannot_confirm_start_or_cancel(string? caller, string? forwardedFor)
    {
        using IHost host = await StartAsync(caller);
        HttpClient client = host.GetTestClient();
        if (forwardedFor is not null)
        {
            client.DefaultRequestHeaders.Add("X-Forwarded-For", forwardedFor);
        }

        foreach (string path in new[] { "confirm", "jobs", "jobs/x/cancel" })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync("/api/engines/" + path, Json(Install))).StatusCode);
        }
    }

    [Theory]
    [InlineData("::1", null, true)]
    [InlineData("::ffff:127.0.0.1", null, true)]
    [InlineData("127.0.0.1", "127.0.0.1", true)]
    public void This_computer_is_recognised_in_every_form(string caller, string? forwardedFor, bool expected)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(caller);
        if (forwardedFor is not null)
        {
            context.Request.Headers["X-Forwarded-For"] = forwardedFor;
        }

        Assert.Equal(expected, EngineInstallEndpoints.IsFromThisComputer(context));
    }

    [Fact]
    public async Task An_unknown_job_cannot_be_cancelled()
    {
        using IHost host = await StartAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await host.GetTestClient().PostAsync("/api/engines/jobs/none/cancel", null)).StatusCode);
    }
}
