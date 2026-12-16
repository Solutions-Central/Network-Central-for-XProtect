using System;
using System.Collections.Generic;
using System.Linq;

namespace NetworkCentral.Core.Network
{
    public enum DeviceRole
    {
        Other,
        Gateway,
        Switch,
        AccessPoint,
    }

    public enum LinkState
    {
        Unknown,
        Up,
        Down,
    }

    public enum PoeState
    {
        /// <summary>The port cannot supply power.</summary>
        NotAvailable,

        /// <summary>The port can supply power but it is turned off in UniFi.</summary>
        Off,

        /// <summary>Power is on, but nothing is drawing it.</summary>
        Idle,

        Delivering,

        /// <summary>The switch is limiting power on this port, usually because its budget is used up.</summary>
        Limited,

        Unknown,
    }

    public sealed record NetworkPort
    {
        public int Index { get; init; }

        public string Name { get; init; } = string.Empty;

        public LinkState Link { get; init; }

        public int? SpeedMbps { get; init; }

        public int? MaxSpeedMbps { get; init; }

        /// <summary>RJ45, SFP, SFP+ and so on, as UniFi reports it.</summary>
        public string Connector { get; init; } = string.Empty;

        public PoeState Poe { get; init; }

        /// <summary>802.3af, 802.3at or 802.3bt when known.</summary>
        public string? PoeStandard { get; init; }

        public double? PoeWatts { get; init; }

        /// <summary>The port this switch uses to reach the rest of the network.</summary>
        public bool IsUplink { get; init; }

        /// <summary>Set when another UniFi device (a switch or an access point) hangs off this port.</summary>
        public string? DownstreamDeviceName { get; init; }

        /// <summary>True when power on this port is on and can be turned off and on again.</summary>
        public bool PoeSwitchable => Poe == PoeState.Delivering || Poe == PoeState.Idle || Poe == PoeState.Limited;
    }

    public sealed record NetworkDevice
    {
        /// <summary>The Integration API id when known, otherwise the MAC address.</summary>
        public string Id { get; init; } = string.Empty;

        /// <summary>Lower case with colons, as produced by <see cref="Mac.Normalize"/>.</summary>
        public string Mac { get; init; } = string.Empty;

        public string Name { get; init; } = string.Empty;

        public string Model { get; init; } = string.Empty;

        public string? Ip { get; init; }

        public DeviceRole Role { get; init; }

        public bool Online { get; init; }

        /// <summary>UniFi's own state word, for example "Online", "Updating" or "Offline".</summary>
        public string State { get; init; } = string.Empty;

        public string? Firmware { get; init; }

        public long? UptimeSeconds { get; init; }

        public string? UplinkDeviceMac { get; init; }

        public int? UplinkPort { get; init; }

        public IReadOnlyList<NetworkPort> Ports { get; init; } = Array.Empty<NetworkPort>();

        /// <summary>The most power the switch can deliver over PoE across all its ports, in watts. Null when the manufacturer does not say.</summary>
        public double? PoeBudgetWatts { get; init; }

        /// <summary>
        /// Power delivered over PoE right now across all ports, in watts: the sum of the ports' watts. Null when no
        /// port reports watts (no port detail), so it is never shown as zero.
        /// </summary>
        public double? PoeUsedWatts => Ports.Any(p => p.PoeWatts != null) ? Ports.Sum(p => p.PoeWatts ?? 0) : (double?)null;

        public bool HasPoe => Ports.Any(p => p.Poe != PoeState.NotAvailable);

        public double PoeWatts => Ports.Sum(p => p.PoeWatts ?? 0);

        public NetworkPort? Port(int index) => Ports.FirstOrDefault(p => p.Index == index);
    }

    public sealed record NetworkClient
    {
        public string Mac { get; init; } = string.Empty;

        public string? Ip { get; init; }

        public string Name { get; init; } = string.Empty;

        public bool Wired { get; init; }

        /// <summary>The switch the client is plugged into, when UniFi reports it.</summary>
        public string? SwitchMac { get; init; }

        /// <summary>The switch's Integration API id, when UniFi reports it.</summary>
        public string? SwitchId { get; init; }

        /// <summary>The switch port, when UniFi reports it. The Integration API alone does not.</summary>
        public int? Port { get; init; }

        public string? Vendor { get; init; }
    }

    /// <summary>One reading of a UniFi site.</summary>
    public sealed record NetworkSnapshot
    {
        public static readonly NetworkSnapshot Empty = new NetworkSnapshot();

        public DateTimeOffset TakenAt { get; init; }

        public string? ApplicationVersion { get; init; }

        public string? SiteName { get; init; }

        public IReadOnlyList<NetworkDevice> Devices { get; init; } = Array.Empty<NetworkDevice>();

        public IReadOnlyList<NetworkClient> Clients { get; init; } = Array.Empty<NetworkClient>();

        /// <summary>
        /// True when the reading includes which port each client is on and how much power each port draws.
        /// The Integration API alone does not report these; they come from the controller's older API.
        /// </summary>
        public bool HasPortDetail { get; init; }

        /// <summary>Why <see cref="HasPortDetail"/> is false, written for an administrator.</summary>
        public string? PortDetailProblem { get; init; }

        public NetworkDevice? DeviceByMac(string? mac)
        {
            string? m = Mac.Normalize(mac);
            return m == null ? null : Devices.FirstOrDefault(d => d.Mac == m);
        }

        public NetworkDevice? DeviceById(string? id) => id == null ? null : Devices.FirstOrDefault(d => d.Id == id);

        public NetworkClient? ClientByMac(string? mac)
        {
            string? m = Mac.Normalize(mac);
            return m == null ? null : Clients.FirstOrDefault(c => c.Mac == m);
        }

        public IEnumerable<NetworkClient> ClientsByIp(string? ip) =>
            string.IsNullOrEmpty(ip) ? Enumerable.Empty<NetworkClient>() : Clients.Where(c => string.Equals(c.Ip, ip, StringComparison.OrdinalIgnoreCase));

        public IEnumerable<NetworkClient> ClientsOnPort(string switchMac, int port) =>
            Clients.Where(c => c.SwitchMac == switchMac && c.Port == port);
    }

    public static class Mac
    {
        /// <summary>Turns "AC-CC-8E-12-34-56", "accc8e123456" or "ac:cc:8e:12:34:56" into "ac:cc:8e:12:34:56". Null if it is not a MAC address.</summary>
        public static string? Normalize(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            var hex = new char[12];
            int n = 0;
            foreach (char c in value!)
            {
                if (c == ':' || c == '-' || c == '.' || c == ' ') continue;
                bool isHex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!isHex || n == 12) return null;
                hex[n++] = char.ToLowerInvariant(c);
            }

            if (n != 12) return null;
            return string.Join(":", Enumerable.Range(0, 6).Select(i => new string(hex, i * 2, 2)));
        }
    }
}
