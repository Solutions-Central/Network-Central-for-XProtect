using System;
using System.Collections.Generic;
using System.Linq;
using NetworkCentral.Core.Network;

namespace NetworkCentral.Core.Cameras
{
    public enum CameraHealth
    {
        /// <summary>Not known, for example because its recording server is not answering. Never acted on.</summary>
        Unknown,
        Online,
        Offline,
        Disabled,
    }

    public sealed record XpCamera(Guid Id, string Name, bool Enabled);

    /// <summary>
    /// One piece of hardware in XProtect: a camera, an encoder or a multi-sensor camera. It is the unit that
    /// sits on a switch port, so it is also the unit that gets power cycled.
    /// </summary>
    public sealed record XpHardware
    {
        public Guid Id { get; init; }

        public string Name { get; init; } = string.Empty;

        public string Model { get; init; } = string.Empty;

        /// <summary>The address XProtect connects to, for example "http://192.168.20.11/".</summary>
        public string Address { get; init; } = string.Empty;

        public string? Mac { get; init; }

        public bool Enabled { get; init; } = true;

        public Guid RecordingServerId { get; init; }

        public string RecordingServerName { get; init; } = string.Empty;

        public IReadOnlyList<XpCamera> Cameras { get; init; } = Array.Empty<XpCamera>();

        /// <summary>The host part of <see cref="Address"/>.</summary>
        public string? Host
        {
            get
            {
                if (string.IsNullOrWhiteSpace(Address)) return null;
                string a = Address.Contains("://") ? Address : "http://" + Address;
                return Uri.TryCreate(a, UriKind.Absolute, out Uri? uri) ? uri.Host : null;
            }
        }

        /// <summary>Set by the plugin when <see cref="Address"/> holds a host name it resolved.</summary>
        public string? ResolvedIp { get; init; }

        /// <summary>The IP address to look for in UniFi's client list.</summary>
        public string? Ip => ResolvedIp ?? (System.Net.IPAddress.TryParse(Host, out _) ? Host : null);
    }

    /// <summary>What XProtect knows right now: the hardware, and the state of each camera and recording server.</summary>
    public sealed record CameraInventory
    {
        public static readonly CameraInventory Empty = new CameraInventory();

        public IReadOnlyList<XpHardware> Hardware { get; init; } = Array.Empty<XpHardware>();

        public IReadOnlyDictionary<Guid, CameraHealth> CameraStates { get; init; } = new Dictionary<Guid, CameraHealth>();

        /// <summary>Recording servers that are not answering. Their cameras' states are stale and must not be acted on.</summary>
        public IReadOnlyCollection<Guid> UnavailableRecorders { get; init; } = Array.Empty<Guid>();

        /// <summary>
        /// Rolls camera states up to the hardware. Hardware is offline only when none of its enabled cameras
        /// respond, so a multi-sensor camera with one unused channel is not mistaken for a dead one.
        /// </summary>
        public CameraHealth HealthOf(XpHardware hardware)
        {
            if (!hardware.Enabled) return CameraHealth.Disabled;
            var enabled = hardware.Cameras.Where(c => c.Enabled).ToList();
            if (enabled.Count == 0) return CameraHealth.Disabled;
            if (UnavailableRecorders.Contains(hardware.RecordingServerId)) return CameraHealth.Unknown;

            bool anyOffline = false;
            foreach (XpCamera c in enabled)
            {
                CameraHealth h = CameraStates.TryGetValue(c.Id, out CameraHealth s) ? s : CameraHealth.Unknown;
                if (h == CameraHealth.Online) return CameraHealth.Online;
                if (h == CameraHealth.Offline) anyOffline = true;
            }

            // Every enabled channel is either offline or unknown. Only call it offline when at least one says so
            // and none is merely unknown.
            bool anyUnknown = enabled.Any(c => !CameraStates.TryGetValue(c.Id, out CameraHealth s) || s == CameraHealth.Unknown);
            return anyOffline && !anyUnknown ? CameraHealth.Offline : CameraHealth.Unknown;
        }

        public CameraHealth HealthOf(Guid cameraId) => CameraStates.TryGetValue(cameraId, out CameraHealth s) ? s : CameraHealth.Unknown;

        public XpHardware? HardwareOfCamera(Guid cameraId) => Hardware.FirstOrDefault(h => h.Cameras.Any(c => c.Id == cameraId));
    }

    /// <summary>XProtect, as the service sees it. The plugin reads it from the management and event servers.</summary>
    public interface ICameraSource
    {
        CameraInventory Read();
    }

    /// <summary>Maps XProtect's state words to <see cref="CameraHealth"/>.</summary>
    public static class XpStates
    {
        public static CameraHealth FromItemState(string? state) => state switch
        {
            "Responding" => CameraHealth.Online,
            "Not Responding" => CameraHealth.Offline,
            "Disabled" => CameraHealth.Disabled,
            _ => CameraHealth.Unknown,
        };

        public static bool IsServerDown(string? state) => state == "Server Not Responding" || state == "Not Responding";

        /// <summary>Normalizes a MAC address read from a driver setting, which may use any separator.</summary>
        public static string? MacFromDriverSetting(string? value) => Mac.Normalize(value);
    }
}
