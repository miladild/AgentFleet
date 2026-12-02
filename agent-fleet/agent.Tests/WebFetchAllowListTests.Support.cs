using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Configuration;
using System.Net;
using System.Text.Json;

namespace AgentFleet.Tests;

public sealed partial class WebFetchAllowListTests : IDisposable
{
    private readonly string _directory = ScratchPaths.Unique("fleet-fetch-hosts-");
    private string ConfigPath => Path.Combine(_directory, "fleet.config.json");
    private static readonly JsonSerializerOptions CamelCase = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public WebFetchAllowListTests() => Directory.CreateDirectory(_directory);
    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static FleetConfig Config(IReadOnlyList<string>? allowedHosts, IReadOnlyList<string>? internalHosts = null,
        string nodeUrl = "http://192.0.2.80/v1") =>
        new("triage", "conservative", false,
            [new FleetNodeConfig("hub", nodeUrl, "model", "local", FleetTiers.Heavy, Fallback: true)],
            new Dictionary<string, FleetToolConfig> { ["webFetch"] = new(true, internalHosts, allowedHosts) });

    private sealed class FetchProbe
    {
        public List<string> Resolved { get; } = [];
        public List<Uri> Requests { get; } = [];
        public int Handlers { get; private set; }
        public string Address { get; init; } = "192.0.2.90";
        public string? Redirect { get; init; }

        public Task<string> Fetch(string url, FleetConfig config) => WebTools.FetchUrlAsync(url,
            new WebFetchDependencies(
                config,
                NullLogger.Instance,
                (host, _) =>
                {
                    Resolved.Add(host);
                    return Task.FromResult(new[] { IPAddress.Parse(Address) });
                },
                (_, _) =>
                {
                    Handlers++;
                    return new ReplyHandler(request =>
                    {
                        Requests.Add(request.RequestUri!);
                        return Redirect is not null && Requests.Count == 1
                            ? new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri(Redirect, UriKind.RelativeOrAbsolute) } }
                            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("readable page") };
                    });
                }),
            CancellationToken.None);
    }

    private static string Refusal(string host) =>
        $"web_fetch only reads the hosts listed in tools.webFetch.allowedHosts; {host} is not on the list.";

    private FleetConfigStore Open(Action<string, string>? replace = null) => new(new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["FLEET_CONFIG_PATH"] = ConfigPath }).Build(), replace);
}
