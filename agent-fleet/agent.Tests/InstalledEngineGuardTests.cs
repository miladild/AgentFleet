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
    private readonly ManualClock _clock = new();
    private int _stops;
    private int _failingStops;

    public void Dispose()
    {
        _environment.Dispose();
        _folder.Dispose();
    }

    // A guard on this computer that finds a Magnitude nobody listed when it runs, and Strata as the fleet's own machine when asked for.
    private GraphicsCardGuard Guard(FakeCardComputer computer, bool magnitudeRuns = true, bool serving = false, params FleetNodeDefinition[] machines)
    {
        var guard = new GraphicsCardGuard(() => new HttpClient(computer, disposeHandler: false), _clock, pause: (_, _) => Task.CompletedTask,
            stopMagnitude: _ =>
            {
                _stops++;
                if (_failingStops-- > 0)
                {
                    return Task.FromResult(EngineUnload.Failed("its command-line program ended with exit code 1") with { MayPass = true });
                }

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
    public async Task A_run_of_requests_beside_it_stops_it_once_and_a_later_request_stops_it_again()
    {
        GraphicsCardGuard guard = Guard(new FakeCardComputer(), machines: FakeCardComputer.Strata(Strata.ToString()));

        for (int request = 0; request < 3; request++)
        {
            using CardLease lease = await guard.ForEngineAsync(Strata, CancellationToken.None);
            Assert.True(lease.Verdict.Clear);
        }

        Assert.Equal(1, _stops);
        _clock.Advance(TimeSpan.FromSeconds(4));
        (await guard.ForEngineAsync(Strata, CancellationToken.None)).Dispose();
        Assert.Equal(2, _stops);
    }

    [Fact]
    public async Task One_that_cannot_be_stopped_yet_because_it_is_starting_is_asked_again()
    {
        _failingStops = 3;
        GraphicsCardGuard guard = Guard(new FakeCardComputer(), machines: FakeCardComputer.Strata(Strata.ToString()));

        using CardLease lease = await guard.ForEngineAsync(Strata, CancellationToken.None);

        Assert.True(lease.Verdict.Clear);
        Assert.Equal(4, _stops);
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
