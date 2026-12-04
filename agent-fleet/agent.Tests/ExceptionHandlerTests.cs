using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace AgentFleet.Tests;

public sealed class ExceptionHandlerTests
{
    [Fact]
    public async Task A_throwing_endpoint_answers_500_with_the_generic_error_and_no_exception_text()
    {
        using IHost host = await new HostBuilder()
            .ConfigureWebHost(web => web
                .UseTestServer()
                .ConfigureServices(services =>
                {
                    services.AddRouting();
                    services.AddExceptionHandler<FleetExceptionHandler>();
                })
                .Configure(app =>
                {
                    app.UseExceptionHandler(FleetExceptionHandler.Fallback);
                    app.UseRouting();
                    app.UseEndpoints(endpoints => endpoints.MapGet("/throws", () => { throw new InvalidOperationException("secret-detail-42"); }));
                }))
            .StartAsync();

        HttpResponseMessage response = await host.GetTestClient().GetAsync("/throws");
        string text = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(FleetExceptionHandler.GenericMessage, JsonDocument.Parse(text).RootElement.GetProperty("error").GetString());
        Assert.DoesNotContain("secret-detail-42", text);
        Assert.DoesNotContain("InvalidOperationException", text);
    }
}
