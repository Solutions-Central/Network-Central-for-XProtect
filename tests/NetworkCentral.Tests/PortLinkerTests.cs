using NetworkCentral.Core.Cameras;
using NetworkCentral.Core.Linking;
using NetworkCentral.Core.Network;

namespace NetworkCentral.Tests;

public class PortLinkerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 13, 9, 0, 0, TimeSpan.Zero);
    private const string Sw = "f4:e2:c6:30:5a:33";

    private static NetworkSnapshot Net(params NetworkClient[] clients) => new()
    {
        Devices = new[]
        {
            new NetworkDevice
            {
                Id = "sw", Mac = Sw, Name = "Warehouse East", Online = true,
                Ports = new[]
                {
                    new NetworkPort { Index = 1, Poe = PoeState.Delivering },
                    new NetworkPort { Index = 2, Poe = PoeState.Delivering },
                    new NetworkPort { Index = 25, IsUplink = true },
                },
            },
        },
        Clients = clients,
        HasPortDetail = true,
    };

    private static XpHardware Hw(string? mac, string address = "http://192.168.20.11/") => new() { Id = Guid.NewGuid(), Name = "Cam", Mac = mac, Address = address };

    [Fact]
    public void Matches_by_mac_address_first()
    {
        var hw = Hw("AC-CC-8E-11-23-41", "http://192.168.20.99/");
        var net = Net(new NetworkClient { Mac = "ac:cc:8e:11:23:41", Ip = "192.168.20.11", Wired = true, SwitchMac = Sw, Port = 1 });

        CameraPort link = new PortLinker().Resolve(new[] { hw }, net, _ => null, T0)[hw.Id];

        Assert.Equal(LinkSource.MacAddress, link.Source);
        Assert.Equal(1, link.Port);
        Assert.Equal(Sw, link.SwitchMac);
    }

    [Fact]
    public void Falls_back_to_the_ip_address_and_learns_the_mac()
    {
        var hw = Hw(null);
        var linker = new PortLinker();
        linker.Resolve(new[] { hw }, Net(new NetworkClient { Mac = "ac:cc:8e:11:23:41", Ip = "192.168.20.11", Wired = true, SwitchMac = Sw, Port = 2 }), _ => null, T0);

        // Later the camera has a new IP address; the learned MAC still finds it.
        CameraPort link = linker.Resolve(new[] { hw }, Net(new NetworkClient { Mac = "ac:cc:8e:11:23:41", Ip = "192.168.20.50", Wired = true, SwitchMac = Sw, Port = 2 }), _ => null, T0.AddHours(1))[hw.Id];

        Assert.Equal(LinkSource.MacAddress, link.Source);
        Assert.Equal(2, link.Port);
    }

    [Fact]
    public void Remembers_the_port_when_an_offline_camera_drops_out_of_the_client_list()
    {
        var hw = Hw("ac:cc:8e:11:23:41");
        var linker = new PortLinker();
        linker.Resolve(new[] { hw }, Net(new NetworkClient { Mac = "ac:cc:8e:11:23:41", Wired = true, SwitchMac = Sw, Port = 1 }), _ => null, T0);

        CameraPort link = linker.Resolve(new[] { hw }, Net(), _ => null, T0.AddMinutes(5))[hw.Id];

        Assert.Equal(LinkSource.Remembered, link.Source);
        Assert.Equal(1, link.Port);
        Assert.Equal(T0, link.LastSeen);
    }

    [Fact]
    public void Memory_survives_a_restart()
    {
        var hw = Hw("ac:cc:8e:11:23:41");
        var linker = new PortLinker();
        linker.Resolve(new[] { hw }, Net(new NetworkClient { Mac = "ac:cc:8e:11:23:41", Wired = true, SwitchMac = Sw, Port = 1 }), _ => null, T0);
        Assert.True(linker.MemoryChanged);
        string saved = linker.ExportMemory().ToString();
        Assert.False(linker.MemoryChanged);

        var restarted = new PortLinker();
        restarted.ImportMemory(NetworkCentral.Core.Text.Json.Parse(saved));
        CameraPort link = restarted.Resolve(new[] { hw }, Net(), _ => null, T0.AddDays(1))[hw.Id];

        Assert.Equal(1, link.Port);
        Assert.Equal(LinkSource.Remembered, link.Source);
    }

    [Fact]
    public void A_dead_cameras_ip_address_handed_to_another_device_does_not_move_the_camera()
    {
        var hw = Hw("ac:cc:8e:11:23:41");
        var linker = new PortLinker();
        linker.Resolve(new[] { hw }, Net(new NetworkClient { Mac = "ac:cc:8e:11:23:41", Ip = "192.168.20.11", Wired = true, SwitchMac = Sw, Port = 1 }), _ => null, T0);

        // The camera is dead; DHCP gave its address to a laptop on port 2.
        var later = Net(new NetworkClient { Mac = "aa:bb:cc:00:00:01", Ip = "192.168.20.11", Wired = true, SwitchMac = Sw, Port = 2 });
        CameraPort link = linker.Resolve(new[] { hw }, later, _ => null, T0.AddHours(1), _ => false)[hw.Id];

        Assert.Equal(1, link.Port);
        Assert.Equal(LinkSource.Remembered, link.Source);
    }

    [Fact]
    public void An_ip_address_alone_is_trusted_only_while_the_camera_responds()
    {
        var hw = Hw(null);
        var net = Net(new NetworkClient { Mac = "aa:bb:cc:00:00:01", Ip = "192.168.20.11", Wired = true, SwitchMac = Sw, Port = 2 });

        Assert.False(new PortLinker().Resolve(new[] { hw }, net, _ => null, T0, _ => false)[hw.Id].HasPort);
        CameraPort online = new PortLinker().Resolve(new[] { hw }, net, _ => null, T0, _ => true)[hw.Id];
        Assert.Equal(LinkSource.IpAddress, online.Source);
        Assert.Equal(2, online.Port);
    }

    [Fact]
    public void A_driver_reporting_another_interfaces_mac_still_matches_by_ip_while_online()
    {
        var hw = Hw("00:00:00:00:00:99");
        var net = Net(new NetworkClient { Mac = "ac:cc:8e:11:23:41", Ip = "192.168.20.11", Wired = true, SwitchMac = Sw, Port = 1 });
        var linker = new PortLinker();
        Assert.Equal(1, linker.Resolve(new[] { hw }, net, _ => null, T0, _ => true)[hw.Id].Port);

        // Later, offline, the learned MAC keeps it on its port.
        CameraPort link = linker.Resolve(new[] { hw }, Net(new NetworkClient { Mac = "ac:cc:8e:11:23:41", Wired = true, SwitchMac = Sw, Port = 1 }), _ => null, T0.AddMinutes(5), _ => false)[hw.Id];
        Assert.Equal(LinkSource.MacAddress, link.Source);
    }

    [Fact]
    public void A_manual_port_wins()
    {
        var hw = Hw("ac:cc:8e:11:23:41");
        var net = Net(new NetworkClient { Mac = "ac:cc:8e:11:23:41", Wired = true, SwitchMac = Sw, Port = 1 });

        CameraPort link = new PortLinker().Resolve(new[] { hw }, net, _ => new ManualPort(Sw.ToUpperInvariant(), 2), T0)[hw.Id];

        Assert.Equal(LinkSource.Manual, link.Source);
        Assert.Equal(2, link.Port);
        Assert.Equal(Sw, link.SwitchMac);
    }

    [Fact]
    public void Ignores_uplink_ports_which_mean_the_camera_is_behind_another_switch()
    {
        var hw = Hw("ac:cc:8e:11:23:41");
        var net = Net(new NetworkClient { Mac = "ac:cc:8e:11:23:41", Wired = true, SwitchMac = Sw, Port = 25 });

        CameraPort link = new PortLinker().Resolve(new[] { hw }, net, _ => null, T0)[hw.Id];

        Assert.False(link.HasPort);
        Assert.Equal(Sw, link.SwitchMac);
    }

    [Fact]
    public void Without_port_detail_it_knows_the_switch_but_not_the_port()
    {
        var hw = Hw("ac:cc:8e:11:23:41");
        var net = Net(new NetworkClient { Mac = "ac:cc:8e:11:23:41", Wired = true, SwitchMac = Sw, SwitchId = "sw" }) with { HasPortDetail = false };

        CameraPort link = new PortLinker().Resolve(new[] { hw }, net, _ => null, T0)[hw.Id];

        Assert.Equal(Sw, link.SwitchMac);
        Assert.Null(link.Port);
    }

    [Fact]
    public void Wireless_cameras_have_no_port()
    {
        var hw = Hw("ac:cc:8e:11:23:41");
        var net = Net(new NetworkClient { Mac = "ac:cc:8e:11:23:41", Wired = false, SwitchId = "ap" });

        CameraPort link = new PortLinker().Resolve(new[] { hw }, net, _ => null, T0)[hw.Id];

        Assert.True(link.Wireless);
        Assert.False(link.HasPort);
    }
}
