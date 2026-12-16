using NetworkCentral.Core.Network;
using NetworkCentral.Core.Text;
using NetworkCentral.Vendors.Unifi;

namespace NetworkCentral.Tests;

public class UnifiParserTests
{
    // Shapes follow the UniFi Network Integration API (v1) and the console's stat/device and stat/sta replies.
    internal const string SwitchDetails = """
        {"id":"7f0c1d2e-0000-4000-8000-000000000001","name":"Warehouse East","model":"USW Pro Max 24 PoE","supported":true,
         "macAddress":"F4:E2:C6:30:5A:33","ipAddress":"192.168.1.3","state":"ONLINE","firmwareVersion":"7.1.26",
         "uplink":{"deviceId":"7f0c1d2e-0000-4000-8000-000000000000"},
         "features":{"switching":{}},
         "interfaces":{"ports":[
           {"idx":1,"state":"UP","connector":"RJ45","maxSpeedMbps":2500,"speedMbps":1000,"poe":{"standard":"802.3bt","type":3,"enabled":true,"state":"UP"}},
           {"idx":2,"state":"DOWN","connector":"RJ45","maxSpeedMbps":2500,"poe":{"standard":"802.3at","type":2,"enabled":true,"state":"DOWN"}},
           {"idx":3,"state":"UP","connector":"RJ45","maxSpeedMbps":2500,"speedMbps":2500,"poe":{"standard":"802.3at","type":2,"enabled":false,"state":"DOWN"}},
           {"idx":25,"state":"UP","connector":"SFPPLUS","maxSpeedMbps":10000,"speedMbps":10000}
         ]}}
        """;

    internal const string LegacyDevices = """
        {"meta":{"rc":"ok"},"data":[
          {"_id":"x","mac":"f4:e2:c6:30:5a:33","ip":"192.168.1.3","name":"Warehouse East","model":"US24PM","type":"usw","state":1,"version":"7.1.26","uptime":86400,"total_max_power":400,
           "uplink":{"uplink_mac":"f4:e2:c6:20:5a:32","uplink_remote_port":26},
           "port_table":[
             {"port_idx":1,"name":"Loading Dock 1","up":true,"speed":1000,"port_poe":true,"poe_enable":true,"poe_mode":"auto","poe_power":"6.40","poe_good":true},
             {"port_idx":2,"name":"Port 2","up":false,"speed":0,"port_poe":true,"poe_enable":true,"poe_mode":"auto","poe_power":"0.00"},
             {"port_idx":3,"name":"Port 3","up":true,"speed":2500,"port_poe":true,"poe_enable":false,"poe_mode":"off","poe_power":"0.00"},
             {"port_idx":25,"name":"SFP+ 1","up":true,"speed":10000,"media":"SFP+","is_uplink":true}
           ]},
          {"_id":"y","mac":"f4:e2:c6:60:5a:36","ip":"192.168.1.6","name":"Yard Pole","model":"USF5P","type":"usw","state":1,
           "uplink":{"uplink_mac":"f4:e2:c6:30:5a:33","uplink_remote_port":2},"port_table":[]}
        ]}
        """;

    internal const string LegacyClients = """
        {"meta":{"rc":"ok"},"data":[
          {"mac":"AC:CC:8E:11:23:41","ip":"192.168.20.11","hostname":"axis-accc8e112341","name":"","oui":"Axis","is_wired":true,"sw_mac":"f4:e2:c6:30:5a:33","sw_port":1},
          {"mac":"3c:ec:ef:10:22:01","ip":"192.168.1.20","hostname":"rec1","is_wired":true,"sw_mac":"f4:e2:c6:20:5a:32","sw_port":3},
          {"mac":"9a:00:00:00:00:01","ip":"192.168.30.5","hostname":"phone","is_wired":false}
        ]}
        """;

    [Fact]
    public void Reads_ports_and_poe_from_the_integration_api()
    {
        NetworkDevice d = UnifiParser.ParseIntegrationDevice(Json.Missing, Json.Parse(SwitchDetails));
        Assert.Equal("f4:e2:c6:30:5a:33", d.Mac);
        Assert.Equal(DeviceRole.Switch, d.Role);
        Assert.True(d.Online);
        Assert.Equal(4, d.Ports.Count);
        Assert.Equal(PoeState.Delivering, d.Port(1)!.Poe);
        Assert.Equal("802.3bt", d.Port(1)!.PoeStandard);
        Assert.Equal(LinkState.Down, d.Port(2)!.Link);
        Assert.Equal(PoeState.Idle, d.Port(2)!.Poe);
        Assert.Null(d.Port(2)!.SpeedMbps);
        Assert.Equal(PoeState.Off, d.Port(3)!.Poe);
        Assert.Equal(PoeState.NotAvailable, d.Port(25)!.Poe);
        Assert.Equal("SFP+", d.Port(25)!.Connector);
        Assert.Equal("7f0c1d2e-0000-4000-8000-000000000000", UnifiParser.IntegrationUplinkId(Json.Parse(SwitchDetails)));
    }

    [Fact]
    public void Device_list_entries_use_string_arrays_for_features()
    {
        Json overview = Json.Parse("{\"id\":\"a\",\"name\":\"Gateway\",\"model\":\"UDM Pro\",\"macAddress\":\"f4:e2:c6:10:5a:31\",\"ipAddress\":\"192.168.1.1\",\"state\":\"ONLINE\",\"features\":[\"switching\",\"gateway\"],\"interfaces\":[\"ports\"]}");
        NetworkDevice d = UnifiParser.ParseIntegrationDevice(overview, Json.Missing);
        Assert.Equal(DeviceRole.Gateway, d.Role);
        Assert.Equal("Online", d.State);
    }

    [Fact]
    public void Reads_watts_names_and_uplinks_from_the_older_api_and_merges_them()
    {
        Json legacy = Json.Parse(LegacyDevices);
        NetworkDevice l = UnifiParser.ParseLegacyDevice(legacy["data"][0]);
        Assert.Equal(6.40, l.Port(1)!.PoeWatts);
        Assert.Equal(PoeState.Delivering, l.Port(1)!.Poe);
        Assert.Equal(PoeState.Idle, l.Port(2)!.Poe);
        Assert.Equal(PoeState.Off, l.Port(3)!.Poe);
        Assert.True(l.Port(25)!.IsUplink);
        Assert.Equal(26, l.UplinkPort);

        NetworkDevice merged = UnifiParser.Merge(UnifiParser.ParseIntegrationDevice(Json.Missing, Json.Parse(SwitchDetails)), l);
        Assert.Equal("Loading Dock 1", merged.Port(1)!.Name);
        Assert.Equal(6.40, merged.Port(1)!.PoeWatts);
        Assert.True(merged.Port(25)!.IsUplink);
        Assert.Equal(86400, merged.UptimeSeconds);
        Assert.Equal("7f0c1d2e-0000-4000-8000-000000000001", merged.Id);
    }

    [Fact]
    public void Reads_the_poe_budget_and_totals_what_every_port_draws()
    {
        Json legacy = Json.Parse(LegacyDevices);
        NetworkDevice east = UnifiParser.ParseLegacyDevice(legacy["data"][0]);
        NetworkDevice yard = UnifiParser.ParseLegacyDevice(legacy["data"][1]);

        Assert.Equal(400, east.PoeBudgetWatts);
        Assert.Equal(6.40, east.PoeUsedWatts);
        Assert.Null(yard.PoeBudgetWatts);
        Assert.Null(yard.PoeUsedWatts);
        Assert.Equal(400, UnifiParser.Merge(UnifiParser.ParseIntegrationDevice(Json.Missing, Json.Parse(SwitchDetails)), east).PoeBudgetWatts);
    }

    [Fact]
    public void Marks_ports_that_feed_other_unifi_devices()
    {
        Json legacy = Json.Parse(LegacyDevices);
        var devices = legacy["data"].Items.Select(UnifiParser.ParseLegacyDevice).ToList();
        devices[0] = devices[0] with { Ports = devices[0].Ports };
        var marked = UnifiParser.MarkDownstreamPorts(devices);
        Assert.Equal("Yard Pole", marked[0].Port(2)!.DownstreamDeviceName);
        Assert.Null(marked[0].Port(1)!.DownstreamDeviceName);
    }

    [Fact]
    public void Reads_clients_with_their_switch_port()
    {
        var clients = Json.Parse(LegacyClients)["data"].Items.Select(UnifiParser.ParseLegacyClient).ToList();
        Assert.Equal("ac:cc:8e:11:23:41", clients[0].Mac);
        Assert.Equal("axis-accc8e112341", clients[0].Name);
        Assert.Equal("f4:e2:c6:30:5a:33", clients[0].SwitchMac);
        Assert.Equal(1, clients[0].Port);
        Assert.False(clients[2].Wired);
    }

    [Theory]
    [InlineData("AC-CC-8E-12-34-56", "ac:cc:8e:12:34:56")]
    [InlineData("accc8e123456", "ac:cc:8e:12:34:56")]
    [InlineData("accc.8e12.3456", "ac:cc:8e:12:34:56")]
    [InlineData("not a mac", null)]
    [InlineData("ac:cc:8e:12:34", null)]
    public void Normalizes_mac_addresses(string input, string? expected)
    {
        Assert.Equal(expected, Mac.Normalize(input));
    }
}
