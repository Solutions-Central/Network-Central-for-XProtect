using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NetworkCentral.Core.Cameras;
using NetworkCentral.Core.Network;

namespace NetworkCentral.Core.Demo
{
    /// <summary>
    /// A made-up site that behaves like the real thing: UniFi switches with PoE ports, XProtect cameras on
    /// them, and cameras that come back (or do not) after a power cycle. Used by the tests and the preview
    /// tool. Time comes from the supplied clock, so a whole day can be played in milliseconds.
    /// </summary>
    public sealed class DemoSite : INetworkSource, ICameraSource
    {
        public static readonly Guid RecorderId = new Guid("6c1f2a90-0d5e-4b8a-9f3e-1a2b3c4d5e01");
        public const string RecorderName = "Recorder 1";

        private readonly Func<DateTimeOffset> _clock;
        private readonly object _lock = new object();
        private readonly List<DemoSwitch> _switches = new List<DemoSwitch>();
        private readonly List<DemoCamera> _cameras = new List<DemoCamera>();

        public DemoSite(Func<DateTimeOffset> clock)
        {
            _clock = clock;
            Build();
        }

        /// <summary>Counts power cycles, for tests.</summary>
        public List<(string Switch, int Port, DateTimeOffset At)> Cycles { get; } = new List<(string, int, DateTimeOffset)>();

        /// <summary>When set, every power cycle fails with this message.</summary>
        public string? FailCyclesWith { get; set; }

        /// <summary>When true, reading the network throws, as an unreachable console would.</summary>
        public bool Unreachable { get; set; }

        public IReadOnlyList<XpHardware> AllHardware
        {
            get
            {
                lock (_lock) return _cameras.Select(c => c.Hardware).ToList();
            }
        }

        public XpHardware Hardware(string name)
        {
            lock (_lock) return _cameras.First(c => c.Hardware.Name == name).Hardware;
        }

        public string SwitchMac(string name)
        {
            lock (_lock) return _switches.First(s => s.Name == name).Mac;
        }

        /// <summary>Makes a camera stop responding. It comes back after a power cycle only if <paramref name="recoversOnCycle"/>.</summary>
        public void Fail(string hardwareName, bool recoversOnCycle = true, bool linkStaysUp = true)
        {
            lock (_lock)
            {
                DemoCamera c = _cameras.First(x => x.Hardware.Name == hardwareName);
                c.Responding = false;
                c.RecoversOnCycle = recoversOnCycle;
                c.LinkUp = linkStaysUp;
                c.BackAt = null;
            }
        }

        public void Restore(string hardwareName)
        {
            lock (_lock)
            {
                DemoCamera c = _cameras.First(x => x.Hardware.Name == hardwareName);
                c.Responding = true;
                c.LinkUp = true;
                c.BackAt = null;
            }
        }

        /// <summary>Puts a device that is not in XProtect on a port, for tests.</summary>
        public void AddOtherClient(string switchName, int port, string name, string ip, string mac)
        {
            lock (_lock) _switches.First(s => s.Name == switchName).OtherClients[port] = (name, ip, mac);
        }

        public void SetSwitchOnline(string switchName, bool online)
        {
            lock (_lock) _switches.First(s => s.Name == switchName).Online = online;
        }

        public Task<NetworkSnapshot> ReadAsync(CancellationToken cancellationToken)
        {
            if (Unreachable) throw new NetworkSourceException("The UniFi console at 192.168.1.1 could not be reached (connection timed out).");
            DateTimeOffset now = _clock();
            lock (_lock)
            {
                Advance(now);
                var devices = new List<NetworkDevice>();
                foreach (DemoSwitch s in _switches)
                {
                    var ports = new List<NetworkPort>();
                    for (int i = 1; i <= s.PortCount; i++)
                    {
                        DemoCamera? cam = _cameras.FirstOrDefault(c => c.SwitchMac == s.Mac && c.Port == i);
                        bool uplink = i == s.UplinkPort;
                        DemoSwitch? downSwitch = _switches.FirstOrDefault(d => d.UplinkMac == s.Mac && d.UplinkRemotePort == i);
                        string? downstream = downSwitch?.Name ?? (s.ApPorts.TryGetValue(i, out string? ap) ? ap : null);
                        bool otherUp = s.OtherClients.ContainsKey(i) || downstream != null;
                        bool sfp = i > s.PortCount - s.SfpCount;
                        bool camLink = cam != null && cam.LinkUp && (cam.DarkUntil == null || now >= cam.DarkUntil);
                        bool up = s.Online && (uplink || camLink || otherUp);
                        double? watts = null;
                        PoeState poe = PoeState.NotAvailable;
                        if (!sfp && i <= s.PoePorts)
                        {
                            poe = s.PoeOff.Contains(i) ? PoeState.Off : PoeState.Idle;
                            if (poe == PoeState.Idle && cam != null && (cam.DarkUntil == null || now >= cam.DarkUntil) && cam.LinkUp)
                            {
                                poe = PoeState.Delivering;
                                watts = cam.Watts;
                            }
                            else if (poe == PoeState.Idle && (s.ApPorts.ContainsKey(i) || downSwitch?.PoePowered == true))
                            {
                                // Access points and small switches powered by this port.
                                poe = PoeState.Delivering;
                                watts = s.ApPorts.ContainsKey(i) ? 13.6 : 8.2;
                            }
                        }

                        ports.Add(new NetworkPort
                        {
                            Index = i,
                            Name = cam != null ? cam.Hardware.Name : uplink ? "Uplink" : "Port " + i.ToString(CultureInfo.InvariantCulture),
                            Link = up ? LinkState.Up : LinkState.Down,
                            SpeedMbps = up ? (uplink || sfp ? 10000 : cam?.Speed ?? 1000) : (int?)null,
                            MaxSpeedMbps = sfp ? 10000 : s.MaxSpeed,
                            Connector = sfp ? "SFP+" : "RJ45",
                            Poe = poe,
                            PoeStandard = poe == PoeState.NotAvailable ? null : i <= s.BtPorts ? "802.3bt" : "802.3at",
                            PoeWatts = watts,
                            IsUplink = uplink,
                            DownstreamDeviceName = downstream,
                        });
                    }

                    devices.Add(new NetworkDevice
                    {
                        Id = s.Id,
                        Mac = s.Mac,
                        Name = s.Name,
                        Model = s.Model,
                        Ip = s.Ip,
                        Role = s.Role,
                        Online = s.Online,
                        State = s.Online ? "Online" : "Offline",
                        Firmware = s.Role == DeviceRole.Gateway ? "4.3.6" : "7.1.26",
                        UptimeSeconds = s.Online ? 1_728_000 + s.Ip.Length * 3600 : (long?)null,
                        UplinkDeviceMac = s.UplinkMac,
                        UplinkPort = s.UplinkRemotePort,
                        Ports = ports,
                        PoeBudgetWatts = s.PoeBudget,
                    });
                }

                var clients = new List<NetworkClient>();
                foreach (DemoCamera c in _cameras)
                {
                    DemoSwitch s = _switches.First(x => x.Mac == c.SwitchMac);
                    if (!s.Online || !c.LinkUp || (c.DarkUntil != null && now < c.DarkUntil) || (!c.Responding && !c.LinkUp)) continue;
                    clients.Add(new NetworkClient
                    {
                        Mac = c.ClientMac,
                        Ip = c.Hardware.Ip,
                        Name = c.Hardware.Name,
                        Wired = true,
                        SwitchMac = s.Mac,
                        SwitchId = s.Id,
                        Port = c.Port,
                        Vendor = c.Hardware.Model.Split(' ')[0],
                    });
                }

                foreach (DemoSwitch s in _switches.Where(x => x.Online))
                {
                    foreach (var other in s.OtherClients)
                    {
                        clients.Add(new NetworkClient { Mac = other.Value.Mac, Ip = other.Value.Ip, Name = other.Value.Name, Wired = true, SwitchMac = s.Mac, SwitchId = s.Id, Port = other.Key });
                    }
                }

                return Task.FromResult(new NetworkSnapshot
                {
                    TakenAt = now,
                    ApplicationVersion = "10.0.162",
                    SiteName = "Default",
                    Devices = devices,
                    Clients = clients,
                    HasPortDetail = true,
                });
            }
        }

        public Task PowerCycleAsync(NetworkDevice device, int port, CancellationToken cancellationToken)
        {
            if (FailCyclesWith != null) throw new NetworkSourceException(FailCyclesWith);
            DateTimeOffset now = _clock();
            lock (_lock)
            {
                Cycles.Add((device.Mac, port, now));
                foreach (DemoCamera c in _cameras.Where(x => x.SwitchMac == device.Mac && x.Port == port))
                {
                    // Power drops for a few seconds; the camera boots for about 90 seconds.
                    c.DarkUntil = now.AddSeconds(10);
                    c.LinkAfterDark = c.RecoversOnCycle || c.LinkUp;
                    if (c.RecoversOnCycle) c.BackAt = now.AddSeconds(90);
                    c.Responding = false;
                }
            }

            return Task.CompletedTask;
        }

        public CameraInventory Read()
        {
            DateTimeOffset now = _clock();
            lock (_lock)
            {
                Advance(now);
                var states = new Dictionary<Guid, CameraHealth>();
                foreach (DemoCamera c in _cameras)
                {
                    foreach (XpCamera cam in c.Hardware.Cameras)
                    {
                        states[cam.Id] = !cam.Enabled ? CameraHealth.Disabled : c.Responding ? CameraHealth.Online : CameraHealth.Offline;
                    }
                }

                return new CameraInventory { Hardware = _cameras.Select(c => c.Hardware).ToList(), CameraStates = states };
            }
        }

        public void Dispose()
        {
        }

        private void Advance(DateTimeOffset now)
        {
            foreach (DemoCamera c in _cameras)
            {
                if (c.DarkUntil != null && now >= c.DarkUntil)
                {
                    c.DarkUntil = null;
                    c.LinkUp = c.LinkAfterDark;
                }

                if (c.BackAt != null && now >= c.BackAt)
                {
                    c.BackAt = null;
                    c.Responding = true;
                    c.LinkUp = true;
                }
            }
        }

        private void Build()
        {
            var gw = AddSwitch("Gateway", "UDM Pro", DeviceRole.Gateway, "192.168.1.1", ports: 11, poe: 0, bt: 0, sfp: 2, uplink: 9, uplinkMac: null, uplinkPort: null);
            var core = AddSwitch("MDF Core", "USW Pro 24 PoE", DeviceRole.Switch, "192.168.1.2", ports: 26, poe: 24, bt: 8, sfp: 2, uplink: 25, uplinkMac: gw.Mac, uplinkPort: 10);
            var east = AddSwitch("Warehouse East", "USW Pro Max 24 PoE", DeviceRole.Switch, "192.168.1.3", ports: 26, poe: 24, bt: 8, sfp: 2, uplink: 25, uplinkMac: core.Mac, uplinkPort: 26);
            var west = AddSwitch("Warehouse West", "USW Pro 24 PoE", DeviceRole.Switch, "192.168.1.4", ports: 26, poe: 24, bt: 8, sfp: 2, uplink: 26, uplinkMac: core.Mac, uplinkPort: 21);
            var office = AddSwitch("Front Office", "USW Lite 16 PoE", DeviceRole.Switch, "192.168.1.5", ports: 16, poe: 8, bt: 0, sfp: 0, uplink: 16, uplinkMac: core.Mac, uplinkPort: 23);
            var yard = AddSwitch("Yard Pole", "USW Flex", DeviceRole.Switch, "192.168.1.6", ports: 5, poe: 4, bt: 0, sfp: 0, uplink: 1, uplinkMac: east.Mac, uplinkPort: 20);
            yard.PoePowered = true;
            // PoE budgets for the simulation. The Flex reports none, so the preview also shows that case.
            core.PoeBudget = 400;
            east.PoeBudget = 400;
            west.PoeBudget = 400;
            office.PoeBudget = 45;
            office.ApPorts[1] = "Office AP";
            core.ApPorts[22] = "Warehouse AP";

            core.OtherClients[3] = ("Recorder 1", "192.168.1.20", "3c:ec:ef:10:22:01");
            core.OtherClients[4] = ("Management Server", "192.168.1.21", "3c:ec:ef:10:22:02");
            office.OtherClients[6] = ("Reception PC", "192.168.10.31", "f4:93:9f:31:aa:06");
            office.OtherClients[7] = ("Lobby Display", "192.168.10.32", "d8:3a:dd:44:0b:07");
            west.PoeOff.Add(18);

            int n = 0;
            void Cam(DemoSwitch s, int port, string name, string model, string oui, double watts, int channels = 1, int speed = 1000)
            {
                n++;
                string mac = oui + ":" + (0x10 + n).ToString("x2", CultureInfo.InvariantCulture) + ":" + (0x20 + n * 3 % 200).ToString("x2", CultureInfo.InvariantCulture) + ":" + (0x40 + n).ToString("x2", CultureInfo.InvariantCulture);
                var cams = new List<XpCamera>();
                for (int ch = 1; ch <= channels; ch++)
                {
                    cams.Add(new XpCamera(DemoGuid(n, ch), channels == 1 ? name : name + " " + ch.ToString(CultureInfo.InvariantCulture), true));
                }

                var hw = new XpHardware
                {
                    Id = DemoGuid(n, 0),
                    Name = name,
                    Model = model,
                    Address = "http://10.20.0." + (10 + n).ToString(CultureInfo.InvariantCulture) + "/",
                    Mac = n % 3 == 0 ? null : mac,
                    RecordingServerId = RecorderId,
                    RecordingServerName = RecorderName,
                    Cameras = cams,
                };
                _cameras.Add(new DemoCamera(hw, s.Mac, port, mac, watts, speed));
            }

            Cam(office, 2, "Lobby Entrance", "AXIS P3265-LVE", "ac:cc:8e", 6.1);
            Cam(office, 3, "Reception Desk", "AXIS M3086-V", "b8:a4:4f", 3.4);
            Cam(office, 4, "Front Door", "AXIS P3265-LVE", "ac:cc:8e", 6.3);
            Cam(office, 5, "Main Office Hall", "AXIS M3086-V", "b8:a4:4f", 3.2, speed: 100);
            Cam(core, 1, "Server Room", "AXIS M3086-V", "b8:a4:4f", 3.3);
            Cam(core, 2, "Parking Lot North", "AXIS Q1656-LE", "e8:27:25", 12.4);
            Cam(core, 5, "Parking Lot South", "AXIS Q1656-LE", "e8:27:25", 12.1);
            Cam(core, 6, "Back Door", "Hanwha XNV-8082R", "00:09:18", 7.7);
            Cam(core, 7, "Mail Room", "Bosch FLEXIDOME 5100i", "00:07:5f", 5.9);
            Cam(core, 8, "Corner Multisensor", "AXIS P3727-PLE", "ac:cc:8e", 18.9, channels: 4);
            Cam(east, 1, "Loading Dock 1", "AXIS P3265-LVE", "ac:cc:8e", 6.4);
            Cam(east, 2, "Loading Dock 2", "AXIS P3265-LVE", "ac:cc:8e", 6.2);
            Cam(east, 3, "Loading Dock 3", "AXIS P3265-LVE", "ac:cc:8e", 6.5);
            Cam(east, 4, "Loading Dock 4", "AXIS P3265-LVE", "ac:cc:8e", 6.0);
            Cam(east, 5, "Shipping Office", "AXIS M3086-V", "b8:a4:4f", 3.1);
            Cam(east, 6, "Aisle 1", "Hanwha XNV-8082R", "00:09:18", 7.4);
            Cam(east, 7, "Aisle 2", "Hanwha XNV-8082R", "00:09:18", 7.6);
            Cam(east, 8, "Aisle 3", "Hanwha XNV-8082R", "00:09:18", 7.5);
            Cam(west, 1, "Aisle 4", "Hanwha XNV-8082R", "00:09:18", 7.3);
            Cam(west, 2, "Aisle 5", "Hanwha XNV-8082R", "00:09:18", 7.8);
            Cam(west, 3, "Aisle 6", "Hanwha XNV-8082R", "00:09:18", 7.2);
            Cam(west, 4, "Cold Storage", "Bosch FLEXIDOME 5100i", "00:07:5f", 6.6);
            Cam(west, 5, "Fence Line East", "AXIS Q1656-LE", "e8:27:25", 12.2);
            Cam(west, 6, "Fence Line West", "AXIS Q1656-LE", "e8:27:25", 12.6);
            Cam(west, 9, "Analog Encoder", "AXIS M7104", "ac:cc:8e", 4.4, channels: 4);
            Cam(yard, 2, "Yard Gate", "AXIS P3265-LVE", "ac:cc:8e", 6.8);
            Cam(yard, 3, "Yard PTZ", "AXIS Q6075-E", "ac:cc:8e", 41.5);
            Cam(west, 18, "Dock Office PTZ", "AXIS Q6075-E", "ac:cc:8e", 0);
        }

        private DemoSwitch AddSwitch(string name, string model, DeviceRole role, string ip, int ports, int poe, int bt, int sfp, int uplink, string? uplinkMac, int? uplinkPort)
        {
            int n = _switches.Count + 1;
            var s = new DemoSwitch
            {
                Id = new Guid(0x5a17c4e0 + n, 0x1234, 0x4abc, 0x9d, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, (byte)n).ToString(),
                Mac = "f4:e2:c6:" + (0x10 * n).ToString("x2", CultureInfo.InvariantCulture) + ":5a:" + (0x30 + n).ToString("x2", CultureInfo.InvariantCulture),
                Name = name,
                Model = model,
                Role = role,
                Ip = ip,
                PortCount = ports,
                PoePorts = poe,
                BtPorts = bt,
                SfpCount = sfp,
                UplinkPort = uplink,
                UplinkMac = uplinkMac,
                UplinkRemotePort = uplinkPort,
                MaxSpeed = model.Contains("Max") ? 2500 : 1000,
            };
            _switches.Add(s);
            return s;
        }

        private static Guid DemoGuid(int n, int channel) => new Guid(0x0c0ffee0 + n, (short)channel, 0x4d2e, 0x8a, 0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77);

        private sealed class DemoSwitch
        {
            public string Id = string.Empty;
            public string Mac = string.Empty;
            public string Name = string.Empty;
            public string Model = string.Empty;
            public DeviceRole Role;
            public string Ip = string.Empty;
            public int PortCount;
            public int PoePorts;
            public int BtPorts;
            public int SfpCount;
            public int UplinkPort;
            public string? UplinkMac;
            public int? UplinkRemotePort;
            public int MaxSpeed;
            public bool Online = true;
            public bool PoePowered;
            public double? PoeBudget;
            public HashSet<int> PoeOff = new HashSet<int>();
            public Dictionary<int, string> ApPorts = new Dictionary<int, string>();
            public Dictionary<int, (string Name, string Ip, string Mac)> OtherClients = new Dictionary<int, (string, string, string)>();
        }

        private sealed class DemoCamera
        {
            public DemoCamera(XpHardware hardware, string switchMac, int port, string clientMac, double watts, int speed)
            {
                Hardware = hardware;
                SwitchMac = switchMac;
                Port = port;
                ClientMac = clientMac;
                Watts = watts;
                Speed = speed;
            }

            public XpHardware Hardware { get; }

            public string SwitchMac { get; }

            public int Port { get; }

            public string ClientMac { get; }

            public double Watts { get; }

            public int Speed { get; }

            public bool Responding { get; set; } = true;

            public bool LinkUp { get; set; } = true;

            public bool RecoversOnCycle { get; set; } = true;

            public DateTimeOffset? DarkUntil { get; set; }

            public bool LinkAfterDark { get; set; } = true;

            public DateTimeOffset? BackAt { get; set; }
        }
    }
}
