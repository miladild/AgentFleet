namespace AgentFleet.Tests;

/// <summary>How the text the hardware commands print is read into graphics cards and memory sizes.</summary>
public sealed class MachineHardwareTextTests
{
    [Fact]
    public void Every_card_nvidia_smi_lists_is_kept_with_its_memory_in_gigabytes()
    {
        IReadOnlyList<GpuCard> cards = MachineHardwareText.NvidiaCards("NVIDIA RTX A4000, 16376\r\nNVIDIA GeForce RTX 3060, 12288\n");

        Assert.Equal(2, cards.Count);
        Assert.Equal(new GpuCard("NVIDIA RTX A4000", 16.0), cards[0]);
        Assert.Equal(new GpuCard("NVIDIA GeForce RTX 3060", 12.0), cards[1]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("'nvidia-smi' is not recognized as an internal or external command")]
    [InlineData("NVIDIA-SMI has failed because it couldn't communicate with the NVIDIA driver.")]
    [InlineData("Some card, [N/A]")]
    public void Output_that_is_not_a_card_list_gives_no_cards(string output)
    {
        Assert.Empty(MachineHardwareText.NvidiaCards(output));
    }

    [Fact]
    public void A_card_name_with_a_comma_keeps_the_whole_name()
    {
        IReadOnlyList<GpuCard> cards = MachineHardwareText.NvidiaCards("Quadro RTX 5000, with Max-Q Design, 16384");

        Assert.Equal(new GpuCard("Quadro RTX 5000, with Max-Q Design", 16.0), Assert.Single(cards));
    }

    [Fact]
    public void Linux_memory_is_read_from_the_MemTotal_line_in_kilobytes()
    {
        Assert.Equal(62.7, MachineHardwareText.LinuxMemTotalGb("MemTotal:       65741904 kB"));
        Assert.Null(MachineHardwareText.LinuxMemTotalGb("grep: /proc/meminfo: No such file or directory"));
        Assert.Null(MachineHardwareText.LinuxMemTotalGb(string.Empty));
    }

    [Fact]
    public void Windows_memory_is_read_from_a_plain_byte_count()
    {
        Assert.Equal(63.7, MachineHardwareText.BytesAsGb("68398829568\r\n"));
        Assert.Null(MachineHardwareText.BytesAsGb("Get-CimInstance : Access denied"));
        Assert.Null(MachineHardwareText.BytesAsGb("0"));
    }

    [Fact]
    public void Windows_display_adapters_are_read_from_their_csv_with_the_registry_memory_size()
    {
        const string csv = """
            "DriverDesc","HardwareInformation.qwMemorySize"
            "AMD Radeon(TM) Graphics","536870912"
            "Intel(R) Arc(TM) A770 Graphics","17079205888"
            "DisplayLink USB Device",""
            """;

        IReadOnlyList<GpuCard> cards = MachineHardwareText.WindowsAdapters(csv);

        Assert.Equal(2, cards.Count);
        Assert.Equal(new GpuCard("AMD Radeon(TM) Graphics", 0.5), cards[0]);
        Assert.Equal(new GpuCard("Intel(R) Arc(TM) A770 Graphics", 15.9), cards[1]);
    }

    [Fact]
    public async Task The_SSH_sign_in_goes_to_an_address_that_accepts_and_gives_up_when_none_does()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        int open = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;

        Assert.Equal(System.Net.IPAddress.Loopback, await SshWorkspaceShellFactory.FirstAnsweringAddressAsync("127.0.0.1", open, CancellationToken.None));

        listener.Stop();
        Assert.Null(await SshWorkspaceShellFactory.FirstAnsweringAddressAsync("127.0.0.1", open, CancellationToken.None));
    }

    [Fact]
    public void The_memory_a_model_can_use_at_full_speed_adds_every_card_together()
    {
        var hardware = MachineHardware.Known("ssh", "linux", [new GpuCard("A", 8), new GpuCard("B", 6)], 32, DateTimeOffset.UnixEpoch);

        Assert.Equal(14, hardware.VramGb);
        Assert.Null(MachineHardware.Unknown("No SSH workspace.").VramGb);
        Assert.Equal(0, MachineHardware.Known("ssh", "linux", [], 32, DateTimeOffset.UnixEpoch).VramGb);
    }
}
