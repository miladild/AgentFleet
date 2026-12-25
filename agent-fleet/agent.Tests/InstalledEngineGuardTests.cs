using System.Net.Http.Json;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

/// <summary>
/// An engine that runs on this computer although no machine names it holds the same graphics card, so it is asked off the card like a listed
/// one. Without such an engine nothing extra is asked. Nothing here reaches a real server or program.
/// </summary>
[Collection(JunieEnvironment.Collection)]
public sealed class InstalledEngineGuardTests : IDisposable
{
    private static readonly Uri Ollama = new("http://127.0.0.1:11434/");
    private static readonly Uri Strata = new("http://127.0.0.1:8080/v1");

    private readonly JunieEnvironment _environment = new();
    private readonly ScratchFolder _folder = new("installed-engines");
    private int _stops;

    public void Dispose()
    {
        _environment.Dispose();
        _folder.Dispose();
    }

    // A guard on this computer that finds a Magnitude nobody listed when it runs, and Strata as the fleet's own machine when asked for.
    private GraphicsCardGuard Guard(FakeCardComputer computer, bool magnitudeRuns = true, bool serving = false, params FleetNodeDefinition[] machines)
    {
        var guard = new GraphicsCardGuard(() => new HttpClient(computer, disposeHandler: false), pause: (_, _) => Task.CompletedTask,
            stopMagnitude: _ =>
            {
                _stops++;
                computer.MagnitudeLoaded = false;
                return Task.FromResult(new EngineUnload(EngineUnloadOutcome.Unloaded));
            },
            isServing: _ => serving)
        {
            Installed = () => InstalledEngines.Listening(port => magnitudeRuns && port == NodeApi.MagnitudePort, () => "magnitude")
        };
        guard.UseMachines(machines);
        return guard;
    }

    [Fact]
    public async Task A_magnitude_no_machine_names_gives_the_card_back_before_another_engine_loads()
    {
        var computer = new FakeCardComputer { MagnitudeLoaded = true };
        GraphicsCardGuard guard = Guard(computer, machines: FakeCardComputer.Strata(Strata.ToString()));

        using CardLease lease = await guard.ForEngineAsync(Strata, CancellationToken.None);

        Assert.True(lease.Verdict.Clear);
        Assert.Equal(["the model of Magnitude"], lease.Verdict.Unloaded);
        Assert.False(computer.MagnitudeLoaded);
    }

    [Fact]
    public async Task An_ollama_request_is_guarded_when_the_only_engine_beside_it_is_one_no_machine_names()
    {
        var computer = new FakeCardComputer { MagnitudeLoaded = true };
        GraphicsCardGuard guard = Guard(computer);
        using var client = new HttpClient(new OllamaCardGuardHandler(guard, NullLogger.Instance, computer));

        await client.PostAsJsonAsync(new Uri(Ollama, "api/generate"), new { model = "m", prompt = "hi" });

        Assert.True(guard.HasEngineBeside(Ollama));
        Assert.True(computer.OllamaLoaded);
        Assert.False(computer.BothOnCard);
    }

    [Fact]
    public async Task A_lab_job_takes_the_card_from_an_engine_no_machine_names()
    {
        var computer = new FakeCardComputer { MagnitudeLoaded = true };

        using CardLease lease = await Guard(computer).ForLabJobAsync(Ollama, "a model is being taught", CancellationToken.None);

        Assert.True(lease.Verdict.Clear);
        Assert.False(computer.MagnitudeLoaded);
    }

    [Fact]
    public async Task An_engine_no_machine_names_that_answers_the_fleet_is_not_stopped()
    {
        var computer = new FakeCardComputer { MagnitudeLoaded = true };

        using CardLease lease = await Guard(computer, serving: true).ForOllamaAsync(Ollama, CancellationToken.None);

        Assert.False(lease.Verdict.Clear);
        Assert.Equal(0, _stops);
    }

    [Fact]
    public async Task An_engine_that_does_not_listen_costs_no_call()
    {
        var computer = new FakeCardComputer();
        GraphicsCardGuard guard = Guard(computer, magnitudeRuns: false);

        using CardLease lease = await guard.ForOllamaAsync(Ollama, CancellationToken.None);

        Assert.True(lease.Verdict.Clear);
        Assert.False(guard.HasEngineBeside(Ollama));
        Assert.Empty(computer.Seen);
        Assert.Equal(0, _stops);
    }

    [Fact]
    public async Task An_engine_on_this_computer_is_not_looked_for_beside_a_server_on_another_one()
    {
        var computer = new FakeCardComputer { MagnitudeDown = SocketError.TimedOut };
        GraphicsCardGuard guard = Guard(computer, machines: FakeCardComputer.Strata());

        using CardLease lease = await guard.ForEngineAsync(new Uri(FakeCardComputer.StrataAddress), CancellationToken.None);

        Assert.True(lease.Verdict.Clear);
        Assert.Equal(0, _stops);
    }

    [Fact]
    public async Task The_engine_that_is_asked_is_not_stopped_for_itself()
    {
        GraphicsCardGuard guard = Guard(new FakeCardComputer(), machines: FakeCardComputer.Magnitude("http://localhost:10100/inference/v1"));

        using CardLease lease = await guard.ForEngineAsync(new Uri("http://localhost:10100/inference/v1"), CancellationToken.None);

        Assert.True(lease.Verdict.Clear);
        Assert.Equal(0, _stops);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public void Magnitude_counts_only_when_its_program_is_installed_and_its_port_is_in_use(bool listening, bool installed, bool found)
    {
        IReadOnlyList<FleetNodeDefinition> engines = InstalledEngines.Listening(_ => listening, () => installed ? "magnitude" : null);

        Assert.Equal(found, engines.Any(engine => engine.IsMagnitude && engine.OpenAiEndpoint == new Uri("http://127.0.0.1:10100/inference/v1")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Junie_local_counts_at_the_port_its_own_settings_name_while_it_listens_there(bool listening)
    {
        _environment.UseSettingsFile(_folder.WriteFile("server-config.json", "{\"port\":19555}"));

        IReadOnlyList<FleetNodeDefinition> engines = InstalledEngines.Listening(port => listening && port == 19555, () => null);

        Assert.Equal(listening ? [new Uri("http://127.0.0.1:19555/v1")] : [], engines.Select(engine => engine.OpenAiEndpoint));
    }
}
