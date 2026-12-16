using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NetworkCentral.Core.Activity;
using NetworkCentral.Core.Cameras;
using NetworkCentral.Core.Linking;
using NetworkCentral.Core.Network;
using NetworkCentral.Core.Recovery;
using NetworkCentral.Core.Text;

namespace NetworkCentral.Core.Protocol
{
    /// <summary>Message ids the plugin parts use to talk to each other through XProtect.</summary>
    public static class MessageIds
    {
        public const string ViewRequest = "NetworkCentral.ViewRequest";
        public const string ViewReply = "NetworkCentral.ViewReply";
        public const string PowerCycleRequest = "NetworkCentral.PowerCycleRequest";
        public const string PowerCycleReply = "NetworkCentral.PowerCycleReply";

        /// <summary>The Management Client asks the Event Server for the public key it encrypts secrets with.</summary>
        public const string KeyRequest = "NetworkCentral.KeyRequest";

        public const string KeyReply = "NetworkCentral.KeyReply";

        /// <summary>Someone arranged the switches on the Switches page.</summary>
        public const string OrderRequest = "NetworkCentral.OrderRequest";

        public const string OrderReply = "NetworkCentral.OrderReply";
    }

    public enum ControllerStatus
    {
        Connecting,
        Connected,
        Problem,
    }

    public sealed record ControllerView
    {
        public Guid Id { get; init; }

        public string Name { get; init; } = string.Empty;

        public string Address { get; init; } = string.Empty;

        /// <summary>The manufacturer's id (<see cref="Vendors.INetworkVendor.Id"/>).</summary>
        public string Vendor { get; init; } = Vendors.NetworkVendors.DefaultId;

        public ControllerStatus Status { get; init; }

        public string? Problem { get; init; }

        public string? Version { get; init; }

        public string? SiteName { get; init; }

        public bool HasPortDetail { get; init; }

        public string? PortDetailProblem { get; init; }

        public bool AutoRecovery { get; init; }

        public int OfflineDelayMinutes { get; init; }

        public int StartWaitMinutes { get; init; }

        public int MaxAttempts { get; init; }

        public int AutoCyclesLastHour { get; init; }

        public DateTimeOffset? LastRead { get; init; }
    }

    public sealed record PortView
    {
        public int Index { get; init; }

        public string Name { get; init; } = string.Empty;

        public LinkState Link { get; init; }

        public int? SpeedMbps { get; init; }

        public int? MaxSpeedMbps { get; init; }

        public string Connector { get; init; } = string.Empty;

        public PoeState Poe { get; init; }

        public string? PoeStandard { get; init; }

        public double? PoeWatts { get; init; }

        public bool IsUplink { get; init; }

        public string? Downstream { get; init; }

        /// <summary>XProtect hardware on this port. Ports without any are sent with their number and link only.</summary>
        public IReadOnlyList<Guid> Hardware { get; init; } = Array.Empty<Guid>();

        public string? CannotPowerCycle { get; init; }

        public bool CanPowerCycle => CannotPowerCycle == null;
    }

    public sealed record SwitchView
    {
        public string Mac { get; init; } = string.Empty;

        public Guid ControllerId { get; init; }

        public string Name { get; init; } = string.Empty;

        public string Model { get; init; } = string.Empty;

        public string? Ip { get; init; }

        public DeviceRole Role { get; init; }

        public bool Online { get; init; }

        public string State { get; init; } = string.Empty;

        public string? Firmware { get; init; }

        public long? UptimeSeconds { get; init; }

        public IReadOnlyList<PortView> Ports { get; init; } = Array.Empty<PortView>();

        /// <summary>Watts drawn by the XProtect devices on this switch.</summary>
        public double PoeWatts => Ports.Sum(p => p.PoeWatts ?? 0);

        /// <summary>Watts delivered over PoE on the whole switch, XProtect devices and others together. Null when unknown.</summary>
        public double? PoeUsedWatts { get; init; }

        /// <summary>The switch's PoE budget in watts. Null when the manufacturer does not report it.</summary>
        public double? PoeBudgetWatts { get; init; }

        public PortView? Port(int index) => Ports.FirstOrDefault(p => p.Index == index);
    }

    public sealed record CameraView(Guid Id, string Name, CameraHealth Health);

    /// <summary>Just a switch's name, for the Management Client's "Set Port On" choice, which may name a switch no camera is found on yet.</summary>
    public sealed record SwitchRef(string Mac, string Name, Guid ControllerId);

    /// <summary>One piece of XProtect hardware with where it is plugged in and how recovery sees it.</summary>
    public sealed record DeviceView
    {
        public Guid Id { get; init; }

        public string Name { get; init; } = string.Empty;

        public string Model { get; init; } = string.Empty;

        public string? Ip { get; init; }

        public string? Mac { get; init; }

        public string Recorder { get; init; } = string.Empty;

        public IReadOnlyList<CameraView> Cameras { get; init; } = Array.Empty<CameraView>();

        public CameraHealth Health { get; init; }

        public Guid? ControllerId { get; init; }

        public string? SwitchMac { get; init; }

        public string? SwitchName { get; init; }

        public int? Port { get; init; }

        public LinkSource LinkSource { get; init; }

        public DateTimeOffset? LastSeen { get; init; }

        public bool Wireless { get; init; }

        public RecoveryPhase Phase { get; init; }

        public DateTimeOffset? OfflineSince { get; init; }

        public int Attempts { get; init; }

        public DateTimeOffset? LastCycleAt { get; init; }

        public bool LastCycleManual { get; init; }

        public DateTimeOffset? NextActionAt { get; init; }

        public string? Blocked { get; init; }

        public bool AutoRecovery { get; init; }

        public RecoveryMode Mode { get; init; }

        public string? CannotPowerCycle { get; init; }

        /// <summary>Other devices the same port powers.</summary>
        public IReadOnlyList<string> SharedWith { get; init; } = Array.Empty<string>();

        public bool CanPowerCycle => CannotPowerCycle == null;
    }

    /// <summary>Everything the screens show, built by the Event Server and sent to each client.</summary>
    public sealed record NetworkView
    {
        public static readonly NetworkView Empty = new NetworkView();

        public long Version { get; init; }

        public DateTimeOffset At { get; init; }

        public IReadOnlyList<ControllerView> Controllers { get; init; } = Array.Empty<ControllerView>();

        /// <summary>The UniFi switches XProtect devices are on.</summary>
        public IReadOnlyList<SwitchView> Switches { get; init; } = Array.Empty<SwitchView>();

        /// <summary>Every UniFi switch by name only, for assigning a port by hand.</summary>
        public IReadOnlyList<SwitchRef> AllSwitches { get; init; } = Array.Empty<SwitchRef>();

        public IReadOnlyList<DeviceView> Devices { get; init; } = Array.Empty<DeviceView>();

        public IReadOnlyList<ActivityEntry> Activity { get; init; } = Array.Empty<ActivityEntry>();

        public DeviceView? Device(Guid id) => Devices.FirstOrDefault(d => d.Id == id);

        public DeviceView? DeviceOfCamera(Guid cameraId) => Devices.FirstOrDefault(d => d.Cameras.Any(c => c.Id == cameraId));

        public SwitchView? Switch(string? mac) => mac == null ? null : Switches.FirstOrDefault(s => s.Mac == mac);

        public Json ToJson()
        {
            var consoles = Json.Arr();
            foreach (ControllerView c in Controllers)
            {
                consoles.Add(Json.Obj()
                    .Set("id", c.Id.ToString())
                    .Set("name", c.Name)
                    .Set("address", c.Address)
                    .Set("vendor", c.Vendor)
                    .Set("status", c.Status.ToString())
                    .Set("problem", c.Problem)
                    .Set("version", c.Version)
                    .Set("site", c.SiteName)
                    .Set("portDetail", c.HasPortDetail)
                    .Set("portDetailProblem", c.PortDetailProblem)
                    .Set("auto", c.AutoRecovery)
                    .Set("delay", c.OfflineDelayMinutes)
                    .Set("wait", c.StartWaitMinutes)
                    .Set("attempts", c.MaxAttempts)
                    .Set("lastHour", c.AutoCyclesLastHour)
                    .Set("read", Time(c.LastRead)));
            }

            var switches = Json.Arr();
            foreach (SwitchView s in Switches)
            {
                var ports = Json.Arr();
                foreach (PortView p in s.Ports)
                {
                    var hw = Json.Arr();
                    foreach (Guid h in p.Hardware) hw.Add(Json.Str(h.ToString()));
                    ports.Add(Json.Obj()
                        .Set("idx", p.Index)
                        .Set("name", p.Name)
                        .Set("link", p.Link.ToString())
                        .Set("speed", p.SpeedMbps)
                        .Set("max", p.MaxSpeedMbps)
                        .Set("conn", p.Connector)
                        .Set("poe", p.Poe.ToString())
                        .Set("std", p.PoeStandard)
                        .Set("watts", p.PoeWatts)
                        .Set("uplink", p.IsUplink)
                        .Set("down", p.Downstream)
                        .Set("hw", hw)

                        .Set("no", p.CannotPowerCycle));
                }

                switches.Add(Json.Obj()
                    .Set("mac", s.Mac)
                    .Set("console", s.ControllerId.ToString())
                    .Set("name", s.Name)
                    .Set("model", s.Model)
                    .Set("ip", s.Ip)
                    .Set("role", s.Role.ToString())
                    .Set("online", s.Online)
                    .Set("state", s.State)
                    .Set("fw", s.Firmware)
                    .Set("up", s.UptimeSeconds)
                    .Set("poeUsed", s.PoeUsedWatts)
                    .Set("poeBudget", s.PoeBudgetWatts)
                    .Set("ports", ports));
            }

            var devices = Json.Arr();
            foreach (DeviceView d in Devices)
            {
                var cams = Json.Arr();
                foreach (CameraView c in d.Cameras) cams.Add(Json.Obj().Set("id", c.Id.ToString()).Set("name", c.Name).Set("health", c.Health.ToString()));
                var shared = Json.Arr();
                foreach (string s in d.SharedWith) shared.Add(Json.Str(s));
                devices.Add(Json.Obj()
                    .Set("id", d.Id.ToString())
                    .Set("name", d.Name)
                    .Set("model", d.Model)
                    .Set("ip", d.Ip)
                    .Set("mac", d.Mac)
                    .Set("rs", d.Recorder)
                    .Set("cams", cams)
                    .Set("health", d.Health.ToString())
                    .Set("console", d.ControllerId?.ToString())
                    .Set("switch", d.SwitchMac)
                    .Set("switchName", d.SwitchName)
                    .Set("port", d.Port)
                    .Set("source", d.LinkSource.ToString())
                    .Set("seen", Time(d.LastSeen))
                    .Set("wifi", d.Wireless)
                    .Set("phase", d.Phase.ToString())
                    .Set("since", Time(d.OfflineSince))
                    .Set("attempts", d.Attempts)
                    .Set("cycled", Time(d.LastCycleAt))
                    .Set("manual", d.LastCycleManual)
                    .Set("next", Time(d.NextActionAt))
                    .Set("blocked", d.Blocked)
                    .Set("auto", d.AutoRecovery)
                    .Set("mode", d.Mode.ToString())
                    .Set("no", d.CannotPowerCycle)
                    .Set("shared", shared));
            }

            var activity = Json.Arr();
            foreach (ActivityEntry a in Activity) activity.Add(a.ToJson());
            var all = Json.Arr();
            foreach (SwitchRef s in AllSwitches) all.Add(Json.Obj().Set("mac", s.Mac).Set("name", s.Name).Set("console", s.ControllerId.ToString()));

            return Json.Obj()
                .Set("v", Version)
                .Set("at", Time(At))
                .Set("consoles", consoles)
                .Set("switches", switches)
                .Set("allSwitches", all)
                .Set("devices", devices)
                .Set("activity", activity);
        }

        public static NetworkView FromJson(Json j)
        {
            return new NetworkView
            {
                Version = j["v"].Long ?? 0,
                At = ParseTime(j["at"]) ?? DateTimeOffset.MinValue,
                Controllers = j["consoles"].Items.Select(c => new ControllerView
                {
                    Id = Guid.TryParse(c["id"].Text, out Guid id) ? id : Guid.Empty,
                    Name = c["name"].Text ?? string.Empty,
                    Address = c["address"].Text ?? string.Empty,
                    Vendor = c["vendor"].Text ?? Vendors.NetworkVendors.DefaultId,
                    Status = Enum<ControllerStatus>(c["status"]),
                    Problem = c["problem"].Text,
                    Version = c["version"].Text,
                    SiteName = c["site"].Text,
                    HasPortDetail = c["portDetail"].Bool == true,
                    PortDetailProblem = c["portDetailProblem"].Text,
                    AutoRecovery = c["auto"].Bool == true,
                    OfflineDelayMinutes = c["delay"].Int ?? 0,
                    StartWaitMinutes = c["wait"].Int ?? 0,
                    MaxAttempts = c["attempts"].Int ?? 0,
                    AutoCyclesLastHour = c["lastHour"].Int ?? 0,
                    LastRead = ParseTime(c["read"]),
                }).ToList(),
                Switches = j["switches"].Items.Select(s => new SwitchView
                {
                    Mac = s["mac"].Text ?? string.Empty,
                    ControllerId = Guid.TryParse(s["console"].Text, out Guid cid) ? cid : Guid.Empty,
                    Name = s["name"].Text ?? string.Empty,
                    Model = s["model"].Text ?? string.Empty,
                    Ip = s["ip"].Text,
                    Role = Enum<DeviceRole>(s["role"]),
                    Online = s["online"].Bool == true,
                    State = s["state"].Text ?? string.Empty,
                    Firmware = s["fw"].Text,
                    UptimeSeconds = s["up"].Long,
                    PoeUsedWatts = s["poeUsed"].Number,
                    PoeBudgetWatts = s["poeBudget"].Number,
                    Ports = s["ports"].Items.Select(p => new PortView
                    {
                        Index = p["idx"].Int ?? 0,
                        Name = p["name"].Text ?? string.Empty,
                        Link = Enum<LinkState>(p["link"]),
                        SpeedMbps = p["speed"].Int,
                        MaxSpeedMbps = p["max"].Int,
                        Connector = p["conn"].Text ?? string.Empty,
                        Poe = Enum<PoeState>(p["poe"]),
                        PoeStandard = p["std"].Text,
                        PoeWatts = p["watts"].Number,
                        IsUplink = p["uplink"].Bool == true,
                        Downstream = p["down"].Text,
                        Hardware = p["hw"].Items.Select(h => Guid.TryParse(h.Text, out Guid g) ? g : Guid.Empty).Where(g => g != Guid.Empty).ToList(),

                        CannotPowerCycle = p["no"].Text,
                    }).ToList(),
                }).ToList(),
                Devices = j["devices"].Items.Select(d => new DeviceView
                {
                    Id = Guid.TryParse(d["id"].Text, out Guid id) ? id : Guid.Empty,
                    Name = d["name"].Text ?? string.Empty,
                    Model = d["model"].Text ?? string.Empty,
                    Ip = d["ip"].Text,
                    Mac = d["mac"].Text,
                    Recorder = d["rs"].Text ?? string.Empty,
                    Cameras = d["cams"].Items.Select(c => new CameraView(Guid.TryParse(c["id"].Text, out Guid g) ? g : Guid.Empty, c["name"].Text ?? string.Empty, Enum<CameraHealth>(c["health"]))).ToList(),
                    Health = Enum<CameraHealth>(d["health"]),
                    ControllerId = Guid.TryParse(d["console"].Text, out Guid c) ? c : (Guid?)null,
                    SwitchMac = d["switch"].Text,
                    SwitchName = d["switchName"].Text,
                    Port = d["port"].Int,
                    LinkSource = Enum<LinkSource>(d["source"]),
                    LastSeen = ParseTime(d["seen"]),
                    Wireless = d["wifi"].Bool == true,
                    Phase = Enum<RecoveryPhase>(d["phase"]),
                    OfflineSince = ParseTime(d["since"]),
                    Attempts = d["attempts"].Int ?? 0,
                    LastCycleAt = ParseTime(d["cycled"]),
                    LastCycleManual = d["manual"].Bool == true,
                    NextActionAt = ParseTime(d["next"]),
                    Blocked = d["blocked"].Text,
                    AutoRecovery = d["auto"].Bool == true,
                    Mode = Enum<RecoveryMode>(d["mode"]),
                    CannotPowerCycle = d["no"].Text,
                    SharedWith = d["shared"].Items.Select(s => s.Text ?? string.Empty).ToList(),
                }).ToList(),
                Activity = j["activity"].Items.Select(ActivityEntry.FromJson).Where(a => a != null).Select(a => a!).ToList(),
                AllSwitches = j["allSwitches"].Items.Select(s => new SwitchRef(s["mac"].Text ?? string.Empty, s["name"].Text ?? string.Empty,
                    Guid.TryParse(s["console"].Text, out Guid sc) ? sc : Guid.Empty)).ToList(),
            };
        }

        internal static Json Time(DateTimeOffset? t) => t == null ? Json.Null : Json.Str(t.Value.ToString("o", CultureInfo.InvariantCulture));

        internal static DateTimeOffset? ParseTime(Json j) =>
            DateTimeOffset.TryParse(j.Text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset t) ? t : (DateTimeOffset?)null;

        private static T Enum<T>(Json j) where T : struct => System.Enum.TryParse(j.Text, out T value) ? value : default;
    }

    public sealed record PowerCycleRequest
    {
        public string RequestId { get; init; } = Guid.NewGuid().ToString("N");

        /// <summary>Power cycle the port this hardware is on.</summary>
        public Guid? HardwareId { get; init; }

        /// <summary>Or power cycle this port directly.</summary>
        public string? SwitchMac { get; init; }

        public int? Port { get; init; }

        /// <summary>The XProtect user asking, for the activity log.</summary>
        public string User { get; init; } = string.Empty;

        public Json ToJson() => Json.Obj()
            .Set("requestId", RequestId)
            .Set("hw", HardwareId?.ToString())
            .Set("switch", SwitchMac)
            .Set("port", Port)
            .Set("user", User);

        public static PowerCycleRequest FromJson(Json j) => new PowerCycleRequest
        {
            RequestId = j["requestId"].Text ?? string.Empty,
            HardwareId = Guid.TryParse(j["hw"].Text, out Guid hw) ? hw : (Guid?)null,
            SwitchMac = Mac.Normalize(j["switch"].Text),
            Port = j["port"].Int,
            User = j["user"].Text ?? string.Empty,
        };
    }

    public sealed record PowerCycleReply(string RequestId, bool Ok, string Message)
    {
        public Json ToJson() => Json.Obj().Set("requestId", RequestId).Set("ok", Ok).Set("message", Message);

        public static PowerCycleReply FromJson(Json j) => new PowerCycleReply(j["requestId"].Text ?? string.Empty, j["ok"].Bool == true, j["message"].Text ?? string.Empty);
    }

    /// <summary>A client asks for the view; "since" lets the Event Server answer "not modified".</summary>
    /// <summary>The new order of the switches, by MAC address, and who arranged them.</summary>
    public sealed record SwitchOrderRequest
    {
        public string RequestId { get; init; } = Guid.NewGuid().ToString("N");

        public IReadOnlyList<string> Macs { get; init; } = Array.Empty<string>();

        public string User { get; init; } = string.Empty;

        public Json ToJson()
        {
            var macs = Json.Arr();
            foreach (string m in Macs) macs.Add(Json.Str(m));
            return Json.Obj().Set("requestId", RequestId).Set("macs", macs).Set("user", User);
        }

        public static SwitchOrderRequest FromJson(Json j) => new SwitchOrderRequest
        {
            RequestId = j["requestId"].Text ?? string.Empty,
            Macs = j["macs"].Items.Select(m => m.Text ?? string.Empty).Where(m => m.Length > 0).ToList(),
            User = j["user"].Text ?? string.Empty,
        };
    }

    public sealed record ViewRequest(string RequestId, long Since)
    {
        public Json ToJson() => Json.Obj().Set("requestId", RequestId).Set("since", Since);

        public static ViewRequest FromJson(Json j) => new ViewRequest(j["requestId"].Text ?? string.Empty, j["since"].Long ?? 0);
    }

    public sealed record ViewReply(string RequestId, NetworkView? View)
    {
        public Json ToJson()
        {
            Json j = Json.Obj().Set("requestId", RequestId);
            if (View == null) j.Set("notModified", true);
            else j.Set("view", View.ToJson());
            return j;
        }

        public static ViewReply FromJson(Json j) =>
            new ViewReply(j["requestId"].Text ?? string.Empty, j["view"].Kind == JsonKind.Object ? NetworkView.FromJson(j["view"]) : null);
    }
}
