using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NetworkCentral.Core.Cameras;
using NetworkCentral.Core.Network;
using NetworkCentral.Core.Text;

namespace NetworkCentral.Core.Linking
{
    public enum LinkSource
    {
        None,

        /// <summary>UniFi saw the hardware's MAC address on the port.</summary>
        MacAddress,

        /// <summary>UniFi saw the hardware's IP address on the port.</summary>
        IpAddress,

        /// <summary>An administrator set the port in the Management Client.</summary>
        Manual,

        /// <summary>
        /// The port the hardware was last seen on. A camera that stops responding often drops out of UniFi's
        /// client list, which is exactly when the port is needed, so the last confirmed port is kept.
        /// </summary>
        Remembered,
    }

    /// <summary>Where one piece of XProtect hardware is plugged in.</summary>
    public sealed record CameraPort
    {
        public Guid HardwareId { get; init; }

        public string? SwitchMac { get; init; }

        public int? Port { get; init; }

        public LinkSource Source { get; init; }

        /// <summary>When UniFi last showed the hardware on this port.</summary>
        public DateTimeOffset? LastSeen { get; init; }

        /// <summary>The MAC address UniFi knows the hardware by.</summary>
        public string? ClientMac { get; init; }

        /// <summary>The hardware is on Wi-Fi, so there is no port to power cycle.</summary>
        public bool Wireless { get; init; }

        public bool HasPort => SwitchMac != null && Port != null;

        public static CameraPort None(Guid hardwareId) => new CameraPort { HardwareId = hardwareId };
    }

    public sealed record ManualPort(string SwitchMac, int Port);

    /// <summary>Finds the switch port for each piece of hardware and remembers it.</summary>
    public sealed class PortLinker
    {
        private readonly Dictionary<Guid, CameraPort> _memory = new Dictionary<Guid, CameraPort>();
        private readonly object _lock = new object();

        /// <summary>True when the remembered ports changed since the last <see cref="ExportMemory"/>.</summary>
        public bool MemoryChanged { get; private set; }

        public IReadOnlyDictionary<Guid, CameraPort> Resolve(
            IEnumerable<XpHardware> hardware,
            NetworkSnapshot network,
            Func<Guid, ManualPort?> manual,
            DateTimeOffset now,
            Func<Guid, bool>? isOnline = null)
        {
            var result = new Dictionary<Guid, CameraPort>();
            lock (_lock)
            {
                foreach (XpHardware hw in hardware)
                {
                    result[hw.Id] = ResolveOne(hw, network, manual(hw.Id), now, isOnline?.Invoke(hw.Id) ?? true);
                }
            }

            return result;
        }

        /// <summary>
        /// A MAC address is the device's identity, so once it is known (from XProtect's hardware settings or
        /// learned earlier) only the MAC address is trusted. An IP address can move to another device, for
        /// example when a dead camera's DHCP lease is handed out again, so a match by IP alone is accepted only
        /// while XProtect says the camera is responding, which proves the address really is the camera.
        /// </summary>
        private CameraPort ResolveOne(XpHardware hw, NetworkSnapshot network, ManualPort? manual, DateTimeOffset now, bool online)
        {
            _memory.TryGetValue(hw.Id, out CameraPort? remembered);

            if (manual != null)
            {
                return new CameraPort { HardwareId = hw.Id, SwitchMac = Mac.Normalize(manual.SwitchMac), Port = manual.Port, Source = LinkSource.Manual, ClientMac = remembered?.ClientMac };
            }

            NetworkClient? client = null;
            LinkSource how = LinkSource.None;
            string? driverMac = Mac.Normalize(hw.Mac);
            string? learnedMac = remembered?.ClientMac;
            if (driverMac != null)
            {
                client = network.ClientByMac(driverMac);
                how = LinkSource.MacAddress;
            }

            if (client == null && learnedMac != null && learnedMac != driverMac)
            {
                client = network.ClientByMac(learnedMac);
                how = LinkSource.MacAddress;
            }

            if (client == null && online && hw.Ip != null)
            {
                var byIp = network.ClientsByIp(hw.Ip).ToList();
                client = byIp.FirstOrDefault(c => c.Wired && c.Port != null) ?? byIp.FirstOrDefault(c => c.Wired) ?? byIp.FirstOrDefault();
                how = LinkSource.IpAddress;
            }

            if (client != null)
            {
                if (!client.Wired)
                {
                    return new CameraPort { HardwareId = hw.Id, Source = how, ClientMac = client.Mac, Wireless = true, LastSeen = now };
                }

                if (client.SwitchMac != null && client.Port != null && !IsInfrastructurePort(network, client.SwitchMac, client.Port.Value))
                {
                    var link = new CameraPort { HardwareId = hw.Id, SwitchMac = client.SwitchMac, Port = client.Port, Source = how, LastSeen = now, ClientMac = client.Mac };
                    Remember(link);
                    return link;
                }

                // UniFi knows the switch but not the port (the Integration API alone), or the hardware sits behind
                // another switch. Keep a remembered port on the same switch; otherwise report the switch only.
                if (remembered != null && remembered.SwitchMac == client.SwitchMac && remembered.Port != null)
                {
                    return remembered with { Source = LinkSource.Remembered };
                }

                return new CameraPort { HardwareId = hw.Id, SwitchMac = client.SwitchMac, Source = how, LastSeen = now, ClientMac = client.Mac };
            }

            if (remembered != null && remembered.HasPort)
            {
                return remembered with { Source = LinkSource.Remembered };
            }

            return CameraPort.None(hw.Id);
        }

        /// <summary>Uplink ports and ports that feed another UniFi device never count as a camera's port.</summary>
        private static bool IsInfrastructurePort(NetworkSnapshot network, string switchMac, int port)
        {
            NetworkPort? p = network.DeviceByMac(switchMac)?.Port(port);
            return p != null && (p.IsUplink || p.DownstreamDeviceName != null);
        }

        private void Remember(CameraPort link)
        {
            if (_memory.TryGetValue(link.HardwareId, out CameraPort? old) && old.SwitchMac == link.SwitchMac && old.Port == link.Port && old.ClientMac == link.ClientMac)
            {
                // Only the time moved; refresh it without marking the memory as changed every poll.
                _memory[link.HardwareId] = link;
                return;
            }

            _memory[link.HardwareId] = link;
            MemoryChanged = true;
        }

        /// <summary>Removes memory for hardware that no longer exists in XProtect.</summary>
        public void Forget(IEnumerable<Guid> keep)
        {
            lock (_lock)
            {
                var set = new HashSet<Guid>(keep);
                foreach (Guid id in _memory.Keys.Where(k => !set.Contains(k)).ToList())
                {
                    _memory.Remove(id);
                    MemoryChanged = true;
                }
            }
        }

        public Json ExportMemory()
        {
            lock (_lock)
            {
                var arr = Json.Arr();
                foreach (CameraPort p in _memory.Values)
                {
                    arr.Add(Json.Obj()
                        .Set("hw", p.HardwareId.ToString())
                        .Set("switch", p.SwitchMac)
                        .Set("port", p.Port)
                        .Set("mac", p.ClientMac)
                        .Set("seen", p.LastSeen?.ToString("o", CultureInfo.InvariantCulture)));
                }

                MemoryChanged = false;
                return arr;
            }
        }

        public void ImportMemory(Json memory)
        {
            lock (_lock)
            {
                foreach (Json m in memory.Items)
                {
                    if (!Guid.TryParse(m["hw"].Text, out Guid hw)) continue;
                    DateTimeOffset? seen = DateTimeOffset.TryParse(m["seen"].Text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset s) ? s : (DateTimeOffset?)null;
                    _memory[hw] = new CameraPort
                    {
                        HardwareId = hw,
                        SwitchMac = Mac.Normalize(m["switch"].Text),
                        Port = m["port"].Int,
                        ClientMac = Mac.Normalize(m["mac"].Text),
                        LastSeen = seen,
                        Source = LinkSource.Remembered,
                    };
                }
            }
        }
    }
}
