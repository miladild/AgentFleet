using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;

namespace AgentFleet.Tests;

/// <summary>Which addresses the model-list check may contact, and that it does not follow a redirect.</summary>
public sealed class ConfigEndpointModelListTests
{
    private static FleetNodeDefinition[] Fleet() =>
    [
        new("worker", new Uri("http://machine-1.example.net:11434/v1"), "m", "code", null, false, false)
    ];

    // Names resolve to the private address 192.168.1.50 unless a test says otherwise; no real lookup happens.
    private static string? Problem(string url, params string[] resolvesTo) => ProblemWith(url, (_, _) =>
        Task.FromResult((resolvesTo.Length == 0 ? ["192.168.1.50"] : resolvesTo).Select(IPAddress.Parse).ToArray()));

    private static string? ProblemWith(string url, ModelListAddressPolicy.Resolver resolver) =>
        ModelListAddressPolicy.ProblemAsync(new Uri(url), Fleet(), resolver, CancellationToken.None).GetAwaiter().GetResult();

    [Fact]
    public void A_local_name_that_resolves_to_a_public_address_is_refused()
    {
        Assert.NotNull(Problem("http://gpu-box.local", "8.8.8.8"));
        Assert.NotNull(Problem("http://gpu-box", "8.8.8.8"));
        Assert.NotNull(Problem("http://gpu-box.lan", "10.0.0.7", "8.8.8.8"));
    }

    [Fact]
    public void A_local_name_that_resolves_to_a_private_address_is_allowed()
    {
        Assert.Null(Problem("http://gpu-box.lan", "10.0.0.7"));
    }

    [Fact]
    public void A_local_name_that_does_not_resolve_is_refused()
    {
        Assert.NotNull(ProblemWith("http://gpu-box.local", (_, _) => throw new System.Net.Sockets.SocketException(11001)));
        Assert.NotNull(ProblemWith("http://gpu-box.local", (_, _) => Task.FromResult(Array.Empty<IPAddress>())));
    }

    [Fact]
    public void A_fleet_machine_passes_without_a_lookup()
    {
        Assert.Null(ProblemWith("http://machine-1.example.net", (_, _) => throw new InvalidOperationException("no lookup expected")));
    }

    [Fact]
    public void A_host_of_a_machine_in_the_fleet_is_allowed_even_when_it_has_a_public_name()
    {
        Assert.Null(Problem("http://machine-1.example.net:11434"));
    }

    [Theory]
    [InlineData("http://127.0.0.1:11434")]
    [InlineData("http://localhost:11434")]
    [InlineData("http://[::1]:11434")]
    [InlineData("http://10.1.2.3:11434")]
    [InlineData("http://172.16.0.9")]
    [InlineData("http://192.168.1.20:11434")]
    [InlineData("http://169.254.10.10")]
    [InlineData("http://[fd12:3456::1]:11434")]
    [InlineData("http://[fe80::1]:11434")]
    [InlineData("https://gpu-box.local")]
    [InlineData("http://gpu-box.lan:11434")]
    [InlineData("http://gpu-box.home.arpa")]
    [InlineData("http://gpu-box:11434")]
    public void A_private_or_local_address_is_allowed(string url)
    {
        Assert.Null(Problem(url));
    }

    [Theory]
    [InlineData("http://example.com")]
    [InlineData("http://8.8.8.8:11434")]
    [InlineData("http://172.32.0.1")]
    [InlineData("http://[2001:4860:4860::8888]")]
    [InlineData("http://192.168.1.1.example.com")]
    public void A_public_host_is_refused_with_a_plain_message(string url)
    {
        string? problem = Problem(url);

        Assert.NotNull(problem);
        Assert.Contains("fleet", problem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ftp://192.168.1.20/")]
    [InlineData("file:///etc/passwd")]
    public void A_scheme_other_than_http_or_https_is_refused(string url)
    {
        Assert.Contains("http", Problem(url) ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public void An_address_with_a_user_name_or_password_is_refused()
    {
        Assert.Contains("user name", Problem("http://user:secret@192.168.1.20:11434") ?? string.Empty, StringComparison.Ordinal);
        Assert.NotNull(Problem("http://user@127.0.0.1:11434"));
    }

    [Fact]
    public async Task A_redirect_is_not_followed_and_comes_back_as_a_bad_gateway()
    {
        int targetHits = 0;
        using var target = new LoopbackServer(_ =>
        {
            targetHits++;
            return (200, "{\"models\":[{\"name\":\"leaked\"}]}", null);
        });
        using var redirector = new LoopbackServer(_ => (302, string.Empty, target.Url + "api/tags"));

        var services = new ServiceCollection();
        ConfigEndpoints.AddModelListClient(services);
        using ServiceProvider provider = services.BuildServiceProvider();

        IResult result = await ConfigEndpoints.InstalledModelsResultAsync(
            new Uri(redirector.Url), provider.GetRequiredService<IHttpClientFactory>(), CancellationToken.None);

        Assert.Equal(0, targetHits);
        var status = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status502BadGateway, status.StatusCode);
    }

    // A tiny HTTP server on a free loopback port that answers every request from the given function.
    private sealed class LoopbackServer : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly Func<HttpListenerRequest, (int Status, string Body, string? Location)> _answer;

        public LoopbackServer(Func<HttpListenerRequest, (int Status, string Body, string? Location)> answer)
        {
            _answer = answer;
            int port;
            using (var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0))
            {
                probe.Start();
                port = ((IPEndPoint)probe.LocalEndpoint).Port;
            }

            Url = $"http://127.0.0.1:{port}/";
            _listener.Prefixes.Add(Url);
            _listener.Start();
            _ = Task.Run(ServeAsync);
        }

        public string Url { get; }

        public void Dispose() => _listener.Close();

        private async Task ServeAsync()
        {
            while (_listener.IsListening)
            {
                try
                {
                    HttpListenerContext context = await _listener.GetContextAsync();
                    (int status, string body, string? location) = _answer(context.Request);
                    context.Response.StatusCode = status;
                    if (location is not null)
                    {
                        context.Response.RedirectLocation = location;
                    }

                    byte[] bytes = System.Text.Encoding.UTF8.GetBytes(body);
                    await context.Response.OutputStream.WriteAsync(bytes);
                    context.Response.Close();
                }
                catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException or InvalidOperationException)
                {
                    return;
                }
            }
        }
    }
}
