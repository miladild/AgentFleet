using System.Net;
using System.Net.Sockets;
using System.Text;

namespace AgentFleet.Tests;

/// <summary>
/// A machine's name can resolve to several addresses, and one of them may accept the connection and then drop every request.
/// These tests run real sockets on the loopback addresses to reproduce that.
/// </summary>
public sealed class MachineConnectorTests
{
    [Fact]
    public void IPv4_addresses_are_tried_before_IPv6_ones_and_link_local_ones_last()
    {
        IPAddress linkLocal = IPAddress.Parse("fe80::1");
        IPAddress uniqueLocal = IPAddress.Parse("fd00::1");
        IPAddress v4 = IPAddress.Parse("192.0.2.10");

        IReadOnlyList<IPAddress> order = new MachineConnector().Order("worker.example.test", 11434, [linkLocal, uniqueLocal, v4]);

        Assert.Equal([v4, uniqueLocal, linkLocal], order);
    }

    [Fact]
    public void An_address_that_was_found_to_work_is_tried_first_for_that_host_and_port_only()
    {
        IPAddress uniqueLocal = IPAddress.Parse("fd00::1");
        IPAddress v4 = IPAddress.Parse("192.0.2.10");
        var connector = new MachineConnector();

        connector.Prefer("worker.example.test", 11434, uniqueLocal);

        Assert.Equal([uniqueLocal, v4], connector.Order("worker.example.test", 11434, [v4, uniqueLocal]));
        Assert.Equal([v4, uniqueLocal], connector.Order("other.example.test", 11434, [uniqueLocal, v4]));
    }

    [Fact]
    public async Task The_SSH_sign_in_goes_to_an_address_that_accepts_and_gives_up_when_none_does()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int open = ((IPEndPoint)listener.LocalEndpoint).Port;

        Assert.Equal(IPAddress.Loopback, await new MachineConnector().FirstAnsweringAddressAsync("127.0.0.1", open, CancellationToken.None));

        listener.Stop();
        Assert.Null(await new MachineConnector().FirstAnsweringAddressAsync("127.0.0.1", open, CancellationToken.None));
    }

    [Fact]
    public async Task An_ssh_sign_in_gets_the_next_address_when_the_first_one_does_not_accept()
    {
        using var listener = new TcpListener(IPAddress.IPv6Loopback, 0);
        listener.Start();
        int open = ((IPEndPoint)listener.LocalEndpoint).Port;
        var connector = new MachineConnector((_, _) => Task.FromResult<IPAddress[]>([IPAddress.Loopback, IPAddress.IPv6Loopback]));

        Assert.Equal(IPAddress.IPv6Loopback, await connector.FirstAnsweringAddressAsync("worker.example.test", open, CancellationToken.None));
    }

    [Fact]
    public async Task A_machine_accepts_a_connection_when_any_of_its_addresses_does()
    {
        using var listener = new TcpListener(IPAddress.IPv6Loopback, 0);
        listener.Start();
        int open = ((IPEndPoint)listener.LocalEndpoint).Port;
        var connector = new MachineConnector((_, _) => Task.FromResult<IPAddress[]>([IPAddress.Loopback, IPAddress.IPv6Loopback]));

        Assert.True(await connector.AcceptsConnectionAsync("worker.example.test", open, CancellationToken.None));

        listener.Stop();
        Assert.False(await connector.AcceptsConnectionAsync("worker.example.test", open, CancellationToken.None));
    }

    [Theory]
    [InlineData(9, true)]
    [InlineData(11, false)]
    public async Task A_name_that_cannot_be_looked_up_for_a_moment_keeps_its_last_addresses_for_ten_minutes(int minutesLater, bool answers)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int open = ((IPEndPoint)listener.LocalEndpoint).Port;
        var clock = new ManualClock();
        bool lookupWorks = true;
        var connector = new MachineConnector(
            (_, _) => lookupWorks ? Task.FromResult<IPAddress[]>([IPAddress.Loopback]) : throw new SocketException((int)SocketError.NoData), clock);
        Assert.NotNull(await connector.FirstAnsweringAddressAsync("worker.example.test", open, CancellationToken.None));

        lookupWorks = false;
        clock.Advance(TimeSpan.FromMinutes(minutesLater));

        Assert.Equal(answers, await connector.FirstAnsweringAddressAsync("worker.example.test", open, CancellationToken.None) is not null);
        Assert.Null(await connector.FirstAnsweringAddressAsync("other.example.test", open, CancellationToken.None));
    }

    [Fact]
    public async Task A_request_reaches_the_machine_when_the_first_resolved_address_drops_every_request()
    {
        (TcpListener v4, TcpListener v6, int port) = ListenOnBothLoopbacks();
        using var stop = new CancellationTokenSource();
        Task answering = AnswerAsync(v4, stop.Token);
        Task dropping = DropAsync(v6, stop.Token);
        var connector = new MachineConnector((_, _) => Task.FromResult<IPAddress[]>([IPAddress.IPv6Loopback, IPAddress.Loopback]));
        using var client = new HttpClient(connector.CreateHandler()) { Timeout = TimeSpan.FromSeconds(10) };

        string reply = await client.GetStringAsync(new Uri($"http://worker.example.test:{port}/api/version"));

        Assert.Equal("ok", reply);
        await stop.CancelAsync();
        v4.Stop();
        v6.Stop();
        await Task.WhenAll(answering, dropping);
    }

    [Fact]
    public async Task A_refused_address_is_passed_over_for_the_next_one()
    {
        var v4 = new TcpListener(IPAddress.Loopback, 0);
        v4.Start();
        int port = ((IPEndPoint)v4.LocalEndpoint).Port;
        using var stop = new CancellationTokenSource();
        Task answering = AnswerAsync(v4, stop.Token);
        // Nothing listens on the IPv6 loopback for this port, and it is preferred, so it is tried first.
        var connector = new MachineConnector((_, _) => Task.FromResult<IPAddress[]>([IPAddress.Loopback, IPAddress.IPv6Loopback]));
        connector.Prefer("worker.example.test", port, IPAddress.IPv6Loopback);
        using var client = new HttpClient(connector.CreateHandler()) { Timeout = TimeSpan.FromSeconds(10) };

        string reply = await client.GetStringAsync(new Uri($"http://worker.example.test:{port}/"));

        Assert.Equal("ok", reply);
        await stop.CancelAsync();
        v4.Stop();
        await answering;
    }

    private static (TcpListener V4, TcpListener V6, int Port) ListenOnBothLoopbacks()
    {
        while (true)
        {
            var v4 = new TcpListener(IPAddress.Loopback, 0);
            v4.Start();
            int port = ((IPEndPoint)v4.LocalEndpoint).Port;
            var v6 = new TcpListener(IPAddress.IPv6Loopback, port);
            try
            {
                v6.Start();
                return (v4, v6, port);
            }
            catch (SocketException)
            {
                v4.Stop();
            }
        }
    }

    private static async Task AnswerAsync(TcpListener listener, CancellationToken stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                using TcpClient client = await listener.AcceptTcpClientAsync(stop);
                NetworkStream stream = client.GetStream();
                await stream.ReadAsync(new byte[4096], stop);
                await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok"u8.ToArray(), stop);
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or SocketException or IOException)
        {
        }
    }

    private static async Task DropAsync(TcpListener listener, CancellationToken stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                using TcpClient client = await listener.AcceptTcpClientAsync(stop);
                await client.GetStream().ReadAsync(new byte[4096], stop);
                client.Client.LingerState = new LingerOption(true, 0);
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or SocketException or IOException)
        {
        }
    }
}
