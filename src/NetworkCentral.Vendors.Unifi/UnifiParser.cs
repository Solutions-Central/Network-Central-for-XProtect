using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NetworkCentral.Core.Network;
using NetworkCentral.Core.Text;

namespace NetworkCentral.Vendors.Unifi
{
    /// <summary>
    /// Turns UniFi replies into the plugin's model. Two sources are combined:
    /// the official Integration API (devices, port link and PoE state, power cycle) and the console's
    /// older API (which port each client is on, watts per port, uplink ports).
    /// </summary>
    public static class UnifiParser
    {
        public static UnifiSite ParseSite(Json s) =>
            new UnifiSite(s["id"].Text ?? string.Empty, s["internalReference"].Text ?? string.Empty, s["name"].Text ?? s["internalReference"].Text ?? string.Empty);

        public static UnifiSite ParseLegacySite(Json s) =>
            new UnifiSite(s["_id"].Text ?? string.Empty, s["name"].Text ?? string.Empty, s["desc"].Text ?? s["name"].Text ?? string.Empty);

        /// <summary>One device from the Integration API. <paramref name="details"/> is the device details reply when it was read.</summary>
        public static NetworkDevice ParseIntegrationDevice(Json overview, Json details)
        {
            Json d = details.Exists ? details : overview;
            string state = d["state"].Text ?? overview["state"].Text ?? "UNKNOWN";
            var ports = new List<NetworkPort>();
            foreach (Json p in d["interfaces"]["ports"].Items)
            {
                int? idx = p["idx"].Int;
                if (idx == null) continue;
                ports.Add(new NetworkPort
                {
                    Index = idx.Value,
                    Name = "Port " + idx.Value.ToString(CultureInfo.InvariantCulture),
                    Link = ParseLink(p["state"].Text),
                    SpeedMbps = PositiveOrNull(p["speedMbps"].Int),
                    MaxSpeedMbps = PositiveOrNull(p["maxSpeedMbps"].Int),
                    Connector = ConnectorText(p["connector"].Text),
                    Poe = ParseIntegrationPoe(p["poe"]),
                    PoeStandard = p["poe"]["standard"].Text,
                });
            }

            return new NetworkDevice
            {
                Id = d["id"].Text ?? overview["id"].Text ?? string.Empty,
                Mac = Mac.Normalize(d["macAddress"].Text ?? overview["macAddress"].Text) ?? string.Empty,
                Name = d["name"].Text ?? overview["name"].Text ?? string.Empty,
                Model = d["model"].Text ?? overview["model"].Text ?? string.Empty,
                Ip = d["ipAddress"].Text ?? overview["ipAddress"].Text,
                Role = RoleFromFeatures(d["features"].Exists ? d["features"] : overview["features"]),
                Online = state == "ONLINE",
                State = StateText(state),
                Firmware = d["firmwareVersion"].Text,
                Ports = ports.OrderBy(p => p.Index).ToList(),
            };
        }

        /// <summary>The Integration API id of the device this one connects up to, when reported.</summary>
        public static string? IntegrationUplinkId(Json details) => details["uplink"]["deviceId"].Text;

        public static NetworkDevice ParseLegacyDevice(Json d)
        {
            string type = d["type"].Text ?? string.Empty;
            int? stateCode = d["state"].Int;
            var ports = new List<NetworkPort>();
            foreach (Json p in d["port_table"].Items)
            {
                int? idx = p["port_idx"].Int;
                if (idx == null) continue;
                ports.Add(ParseLegacyPort(p, idx.Value));
            }

            return new NetworkDevice
            {
                Id = Mac.Normalize(d["mac"].Text) ?? string.Empty,
                Mac = Mac.Normalize(d["mac"].Text) ?? string.Empty,
                Name = d["name"].Text ?? d["model"].Text ?? d["mac"].Text ?? string.Empty,
                Model = d["model_name"].Text ?? d["model"].Text ?? string.Empty,
                Ip = d["ip"].Text,
                Role = type switch
                {
                    "usw" => DeviceRole.Switch,
                    "uap" => DeviceRole.AccessPoint,
                    "ugw" or "udm" or "uxg" => DeviceRole.Gateway,
                    _ => DeviceRole.Other,
                },
                Online = stateCode == 1,
                State = LegacyStateText(stateCode),
                Firmware = d["version"].Text,
                UptimeSeconds = d["uptime"].Long,
                UplinkDeviceMac = Mac.Normalize(d["uplink"]["uplink_mac"].Text),
                UplinkPort = d["uplink"]["uplink_remote_port"].Int,
                Ports = ports.OrderBy(p => p.Index).ToList(),
                PoeBudgetWatts = d["total_max_power"].NumberLoose is double budget && budget > 0 ? budget : (double?)null,
            };
        }

        public static NetworkPort ParseLegacyPort(Json p, int idx)
        {
            bool capable = p["port_poe"].Bool == true;
            bool enabled = p["poe_enable"].Bool == true || (capable && p["poe_mode"].Text is string mode && mode != "off");
            double? watts = p["poe_power"].NumberLoose;
            PoeState poe = !capable ? PoeState.NotAvailable
                : !enabled ? PoeState.Off
                : (watts ?? 0) > 0.05 || p["poe_good"].Bool == true ? PoeState.Delivering
                : PoeState.Idle;
            int? speed = p["speed"].Int;
            bool? up = p["up"].Bool;
            return new NetworkPort
            {
                Index = idx,
                Name = string.IsNullOrWhiteSpace(p["name"].Text) ? "Port " + idx.ToString(CultureInfo.InvariantCulture) : p["name"].Text!,
                Link = up == true ? LinkState.Up : up == false ? LinkState.Down : LinkState.Unknown,
                SpeedMbps = up == true ? PositiveOrNull(speed) : null,
                Connector = p["media"].Text is string media && media.StartsWith("SFP", StringComparison.OrdinalIgnoreCase) ? "SFP" : "RJ45",
                Poe = poe,
                PoeWatts = capable && enabled ? watts : null,
                IsUplink = p["is_uplink"].Bool == true,
            };
        }

        public static NetworkClient ParseLegacyClient(Json c)
        {
            string? name = NonEmpty(c["name"].Text) ?? NonEmpty(c["hostname"].Text);
            string mac = Mac.Normalize(c["mac"].Text) ?? string.Empty;
            return new NetworkClient
            {
                Mac = mac,
                Ip = NonEmpty(c["ip"].Text) ?? NonEmpty(c["last_ip"].Text),
                Name = name ?? mac,
                Wired = c["is_wired"].Bool == true,
                SwitchMac = Mac.Normalize(c["sw_mac"].Text),
                Port = c["sw_port"].Int,
                Vendor = NonEmpty(c["oui"].Text),
            };
        }

        public static NetworkClient ParseIntegrationClient(Json c)
        {
            string mac = Mac.Normalize(c["macAddress"].Text) ?? string.Empty;
            return new NetworkClient
            {
                Mac = mac,
                Ip = NonEmpty(c["ipAddress"].Text),
                Name = NonEmpty(c["name"].Text) ?? mac,
                Wired = c["type"].Text == "WIRED",
                SwitchId = c["uplinkDeviceId"].Text,
            };
        }

        /// <summary>
        /// Lays the older API's port detail over the Integration API's devices: port names, watts, uplink flags,
        /// uptime, and which port each device is connected up through.
        /// </summary>
        public static NetworkDevice Merge(NetworkDevice integration, NetworkDevice? legacy)
        {
            if (legacy == null) return integration;
            var ports = new List<NetworkPort>();
            foreach (NetworkPort p in integration.Ports)
            {
                NetworkPort? lp = legacy.Port(p.Index);
                if (lp == null)
                {
                    ports.Add(p);
                    continue;
                }

                ports.Add(p with
                {
                    Name = lp.Name,
                    PoeWatts = lp.PoeWatts ?? p.PoeWatts,
                    IsUplink = lp.IsUplink,
                    Poe = p.Poe == PoeState.Unknown ? lp.Poe : p.Poe,
                    Link = p.Link == LinkState.Unknown ? lp.Link : p.Link,
                    SpeedMbps = p.SpeedMbps ?? lp.SpeedMbps,
                });
            }

            // Ports only the older API knows about (some models report fewer through the Integration API).
            foreach (NetworkPort lp in legacy.Ports)
            {
                if (integration.Port(lp.Index) == null) ports.Add(lp);
            }

            return integration with
            {
                Ports = ports.OrderBy(p => p.Index).ToList(),
                UptimeSeconds = legacy.UptimeSeconds ?? integration.UptimeSeconds,
                UplinkDeviceMac = legacy.UplinkDeviceMac ?? integration.UplinkDeviceMac,
                UplinkPort = legacy.UplinkPort ?? integration.UplinkPort,
                Model = string.IsNullOrEmpty(integration.Model) ? legacy.Model : integration.Model,
                PoeBudgetWatts = legacy.PoeBudgetWatts ?? integration.PoeBudgetWatts,
            };
        }

        /// <summary>Marks each port that feeds another UniFi device, so it is never mistaken for a camera port.</summary>
        public static IReadOnlyList<NetworkDevice> MarkDownstreamPorts(IReadOnlyList<NetworkDevice> devices, IEnumerable<NetworkDevice>? alsoKnown = null)
        {
            var feeds = new Dictionary<(string, int), string>();
            foreach (NetworkDevice d in (alsoKnown ?? Enumerable.Empty<NetworkDevice>()).Concat(devices))
            {
                if (d.UplinkDeviceMac != null && d.UplinkPort != null) feeds[(d.UplinkDeviceMac, d.UplinkPort.Value)] = d.Name;
            }

            if (feeds.Count == 0) return devices;
            return devices.Select(d => d with
            {
                Ports = d.Ports.Select(p => feeds.TryGetValue((d.Mac, p.Index), out string? name) ? p with { DownstreamDeviceName = name } : p).ToList(),
            }).ToList();
        }

        public static LinkState ParseLink(string? state) => state switch
        {
            "UP" => LinkState.Up,
            "DOWN" => LinkState.Down,
            _ => LinkState.Unknown,
        };

        public static PoeState ParseIntegrationPoe(Json poe)
        {
            if (!poe.Exists || poe.Kind == JsonKind.Null) return PoeState.NotAvailable;
            if (poe["enabled"].Bool == false) return PoeState.Off;
            return poe["state"].Text switch
            {
                "UP" => PoeState.Delivering,
                "DOWN" => PoeState.Idle,
                "LIMITED" => PoeState.Limited,
                _ => PoeState.Unknown,
            };
        }

        public static DeviceRole RoleFromFeatures(Json features)
        {
            bool Has(string name) =>
                features.Kind == JsonKind.Array
                    ? features.Items.Any(f => string.Equals(f.Text, name, StringComparison.OrdinalIgnoreCase))
                    : features[name].Exists;

            if (Has("gateway")) return DeviceRole.Gateway;
            if (Has("switching")) return DeviceRole.Switch;
            if (Has("accessPoint")) return DeviceRole.AccessPoint;
            return DeviceRole.Other;
        }

        public static string StateText(string state) => state switch
        {
            "ONLINE" => "Online",
            "OFFLINE" => "Offline",
            "PENDING_ADOPTION" => "Pending Adoption",
            "UPDATING" => "Updating",
            "GETTING_READY" => "Getting Ready",
            "ADOPTING" => "Adopting",
            "DELETING" => "Deleting",
            "CONNECTION_INTERRUPTED" => "Connection Interrupted",
            "ISOLATED" => "Isolated",
            _ => "Unknown",
        };

        public static string LegacyStateText(int? code) => code switch
        {
            0 => "Offline",
            1 => "Online",
            2 => "Pending Adoption",
            4 => "Updating",
            5 => "Provisioning",
            6 => "Connection Interrupted",
            7 => "Adopting",
            9 => "Adoption Failed",
            10 => "Isolated",
            11 => "Isolated",
            _ => "Unknown",
        };

        private static string ConnectorText(string? connector) => connector switch
        {
            null => string.Empty,
            "SFPPLUS" => "SFP+",
            _ => connector,
        };

        private static int? PositiveOrNull(int? value) => value > 0 ? value : null;

        private static string? NonEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
    }
}
