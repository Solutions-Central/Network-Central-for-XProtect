using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NetworkCentral.Core.Activity;
using NetworkCentral.Core.Cameras;
using NetworkCentral.Core.Linking;
using NetworkCentral.Core.Network;
using NetworkCentral.Core.Protocol;
using NetworkCentral.Core.Recovery;
using NetworkCentral.Core.Text;

namespace NetworkCentral.Core.Service
{
    /// <summary>
    /// The plugin's brain, run by the Event Server. It reads each UniFi console and XProtect, works out which
    /// port every camera is on, lets the recovery engine decide, carries out power cycles (automatic and
    /// requested by operators), writes the activity log, raises XProtect events, and builds the
    /// <see cref="NetworkView"/> the screens show.
    /// </summary>
    public sealed class NetworkService : IDisposable
    {
        /// <summary>A console whose last good reading is older than this is treated as unreachable.</summary>
        public static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(90);

        /// <summary>A port is not power cycled again within this time, whoever asks.</summary>
        public static readonly TimeSpan RepeatGuard = TimeSpan.FromSeconds(30);

        private readonly ICameraSource _cameras;
        private readonly Func<ControllerConfig, INetworkSource> _sourceFactory;
        private readonly IEventSink _events;
        private readonly Func<DateTimeOffset> _clock;
        private readonly string? _dataFolder;
        private readonly RecoveryEngine _engine = new RecoveryEngine();
        private readonly object _lock = new object();
        private readonly Dictionary<(string Switch, int Port), DateTimeOffset> _recentCycles = new Dictionary<(string, int), DateTimeOffset>();

        private List<ControllerRuntime> _consoles = new List<ControllerRuntime>();
        private CameraInventory _inventory = CameraInventory.Empty;
        private bool _inventoryRead;
        private Dictionary<Guid, Resolved> _resolved = new Dictionary<Guid, Resolved>();
        private NetworkView _view = NetworkView.Empty;
        private string _viewKey = string.Empty;
        // Starts from the clock, so a restarted Event Server never repeats a version a client already holds.
        private long _version = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        private List<string> _switchOrder = new List<string>();
        private string? _savedRecovery;

        public NetworkService(ICameraSource cameras, Func<ControllerConfig, INetworkSource> sourceFactory, IEventSink? events = null, Func<DateTimeOffset>? clock = null, string? dataFolder = null)
        {
            _cameras = cameras;
            _sourceFactory = sourceFactory;
            _events = events ?? NullEventSink.Instance;
            _clock = clock ?? (() => DateTimeOffset.UtcNow);
            _dataFolder = dataFolder;
            Activity = new ActivityLog(dataFolder == null ? null : Path.Combine(dataFolder, "activity.log"));
            LoadSwitchOrder();
            LoadRecoveryMemory();
        }

        /// <summary>Raised after the view changed. Handlers run on a worker thread.</summary>
        public event EventHandler? Changed;

        public ActivityLog Activity { get; }

        public NetworkView View
        {
            get
            {
                lock (_lock) return _view;
            }
        }

        public void Configure(IReadOnlyList<ControllerConfig> configs)
        {
            var disposeLater = new List<INetworkSource>();
            lock (_lock)
            {
                var next = new List<ControllerRuntime>();
                foreach (ControllerConfig config in configs)
                {
                    ControllerRuntime? existing = _consoles.FirstOrDefault(c => c.Config.Id == config.Id);
                    if (existing != null && existing.Config.ConnectionKey == config.ConnectionKey)
                    {
                        existing.Config = config;
                        next.Add(existing);
                        continue;
                    }

                    if (existing?.Source != null) disposeLater.Add(existing.Source);
                    var runtime = new ControllerRuntime(config);
                    LoadLinkMemory(runtime);
                    if (existing != null)
                    {
                        // Same console, new settings: keep the last reading so the screens do not go blank.
                        runtime.Snapshot = existing.Snapshot;
                        runtime.LastGood = existing.LastGood;
                    }

                    next.Add(runtime);
                }

                foreach (ControllerRuntime old in _consoles.Where(o => !next.Contains(o) && o.Source != null)) disposeLater.Add(old.Source!);
                _consoles = next;
            }

            foreach (INetworkSource s in disposeLater) s.Dispose();
            Rebuild();
        }

        /// <summary>Reads every console once. Failures are recorded per console; this does not throw.</summary>
        public async Task ReadNetworkAsync(CancellationToken cancellationToken)
        {
            List<ControllerRuntime> list;
            lock (_lock) list = _consoles.ToList();
            await Task.WhenAll(list.Select(rt => ReadOneAsync(rt, cancellationToken))).ConfigureAwait(false);
            Rebuild();
        }

        /// <summary>Reads XProtect's hardware and camera states.</summary>
        public void ReadCameras()
        {
            CameraInventory inventory = _cameras.Read();
            lock (_lock)
            {
                _inventory = inventory;
                _inventoryRead = true;
            }
        }

        /// <summary>Works out links, runs the recovery engine and carries out what it decides.</summary>
        public async Task TickAsync(CancellationToken cancellationToken)
        {
            DateTimeOffset now = _clock();
            List<RecoveryInput> inputs;
            lock (_lock)
            {
                if (!_inventoryRead) return;
                ResolveLinks(now);
                inputs = BuildInputs(now);
            }

            RecoveryResult result = _engine.Evaluate(now, inputs);
            foreach (RecoveryNotice notice in result.Notices) Handle(notice, now);
            foreach (PowerCycleCommand command in result.Commands) await ExecuteAsync(command, cancellationToken).ConfigureAwait(false);

            SaveLinkMemory();
            SaveRecoveryMemory();
            Rebuild();
        }

        /// <summary>An operator's request from the Smart Client.</summary>
        public async Task<PowerCycleReply> PowerCycleAsync(PowerCycleRequest request, CancellationToken cancellationToken)
        {
            DateTimeOffset now = _clock();
            ControllerRuntime? rt;
            NetworkDevice? sw;
            NetworkPort? port;
            List<XpHardware> onPort;
            string? problem;
            lock (_lock)
            {
                (rt, sw, port, onPort, problem) = FindTarget(request, now);
                if (problem == null && sw != null && port != null && _recentCycles.TryGetValue((sw.Mac, port.Index), out DateTimeOffset last) && now - last < RepeatGuard)
                {
                    problem = "This port was power cycled moments ago. Give the device a minute to start.";
                }

                if (problem == null) _recentCycles[(sw!.Mac, port!.Index)] = now;
            }

            if (problem != null) return new PowerCycleReply(request.RequestId, false, problem);

            string where = PortPhrase(port!.Index, sw!.Name);
            string subject = onPort.Count > 0 ? string.Join(", ", onPort.Select(h => h.Name)) : port.Name + " on " + sw.Name;
            string user = string.IsNullOrWhiteSpace(request.User) ? "An operator" : request.User;
            try
            {
                await rt!.Source!.PowerCycleAsync(sw, port.Index, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException && cancellationToken.IsCancellationRequested))
            {
                lock (_lock) _recentCycles.Remove((sw.Mac, port.Index));
                string reason = ex is NetworkSourceException ? ex.Message : "Unexpected error: " + ex.Message;
                Activity.Add(new ActivityEntry
                {
                    At = now,
                    Kind = ActivityKind.PowerCycleFailed,
                    Title = "Power Cycle Failed",
                    Subject = subject,
                    Detail = where + ". " + reason,
                    HardwareId = onPort.FirstOrDefault()?.Id,
                    SwitchName = sw.Name,
                    Port = port.Index,
                    User = request.User,
                });
                Raise(NetworkEventKind.PowerCycleFailed, rt!.Config.Id, onPort.FirstOrDefault(), subject, "Power cycle of " + Lower(where) + " failed: " + reason, sw.Mac);
                Rebuild();
                return new PowerCycleReply(request.RequestId, false, "The power cycle failed. " + reason);
            }

            foreach (XpHardware h in onPort) _engine.RecordManualCycle(h.Id, now);
            Activity.Add(new ActivityEntry
            {
                At = now,
                Kind = ActivityKind.PowerCycle,
                Title = "Power Cycled",
                Subject = subject,
                Detail = where + ". Requested by " + user + ".",
                HardwareId = onPort.FirstOrDefault()?.Id,
                SwitchName = sw.Name,
                Port = port.Index,
                User = request.User,
            });
            Raise(NetworkEventKind.CameraPowerCycled, rt.Config.Id, onPort.FirstOrDefault(), subject, where + " was power cycled by " + user + ".", sw.Mac);
            Rebuild();
            return new PowerCycleReply(request.RequestId, true,
                where + " was power cycled. " + (onPort.Count > 0 ? "The camera usually responds again within two minutes." : "The device should start again shortly."));
        }

        public void Dispose()
        {
            List<ControllerRuntime> list;
            lock (_lock)
            {
                list = _consoles;
                _consoles = new List<ControllerRuntime>();
            }

            foreach (ControllerRuntime rt in list) rt.Source?.Dispose();
        }

        // ---- Reading UniFi ----------------------------------------------------------------------

        private async Task ReadOneAsync(ControllerRuntime rt, CancellationToken ct)
        {
            DateTimeOffset now = _clock();
            if (rt.Config.Problem != null)
            {
                lock (_lock)
                {
                    rt.Problem = rt.Config.Problem;
                    rt.Status = ControllerStatus.Problem;
                }

                return;
            }

            try
            {
                INetworkSource source;
                lock (_lock) source = rt.Source ??= _sourceFactory(rt.Config);
                NetworkSnapshot snapshot = await source.ReadAsync(ct).ConfigureAwait(false);
                bool reconnected;
                List<(NetworkDevice Device, bool Online)> changes;
                lock (_lock)
                {
                    var xprotectSwitches = new HashSet<string>(_resolved.Values.Where(v => v.Controller == rt && v.Link.SwitchMac != null).Select(v => v.Link.SwitchMac!));
                    changes = SwitchChanges(rt.Snapshot, snapshot).Where(c => xprotectSwitches.Contains(c.Item1.Mac)).ToList();
                    rt.Snapshot = snapshot;
                    rt.LastGood = now;
                    rt.Problem = null;
                    rt.Failures = 0;
                    rt.Status = ControllerStatus.Connected;
                    reconnected = rt.ReportedUnreachable;
                    rt.ReportedUnreachable = false;
                }

                if (reconnected)
                {
                    Activity.Add(new ActivityEntry { At = now, Kind = ActivityKind.ControllerConnected, Title = "Controller Connected", Subject = rt.Config.Name, Detail = "The network controller is answering again." });
                    _events.Raise(new NetworkEvent(NetworkEventKind.ControllerConnected, rt.Config.Id, rt.Config.Name, "The network controller " + rt.Config.Name + " is answering again."));
                }

                foreach (var (device, online) in changes)
                {
                    Activity.Add(new ActivityEntry
                    {
                        At = now,
                        Kind = online ? ActivityKind.SwitchOnline : ActivityKind.SwitchOffline,
                        Title = online ? "Switch Online" : "Switch Offline",
                        Subject = device.Name,
                        Detail = online ? "The controller reports the switch online again." : "The controller reports the switch offline (" + device.State + "). Cameras on it are not power cycled while it is down.",
                        SwitchName = device.Name,
                    });
                    _events.Raise(new NetworkEvent(online ? NetworkEventKind.SwitchOnline : NetworkEventKind.SwitchOffline, rt.Config.Id, device.Name,
                        "Switch " + device.Name + (online ? " is online again." : " is offline.")) { SwitchMac = device.Mac });
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                bool report;
                lock (_lock)
                {
                    rt.Failures++;
                    rt.Problem = ex is NetworkSourceException ? ex.Message : "Unexpected error: " + ex.Message;
                    rt.Status = ControllerStatus.Problem;
                    report = rt.Failures >= 3 && !rt.ReportedUnreachable;
                    if (report) rt.ReportedUnreachable = true;
                    if (!(ex is NetworkSourceException))
                    {
                        // Start from a clean connection after anything unexpected.
                        rt.Source?.Dispose();
                        rt.Source = null;
                    }
                }

                if (report)
                {
                    Activity.Add(new ActivityEntry { At = now, Kind = ActivityKind.ControllerUnreachable, Title = "Controller Unreachable", Subject = rt.Config.Name, Detail = rt.Problem + " Nothing is power cycled until it answers again." });
                    _events.Raise(new NetworkEvent(NetworkEventKind.ControllerUnreachable, rt.Config.Id, rt.Config.Name, "The network controller " + rt.Config.Name + " is not answering: " + rt.Problem));
                }
            }
        }

        private static List<(NetworkDevice, bool)> SwitchChanges(NetworkSnapshot before, NetworkSnapshot after)
        {
            var changes = new List<(NetworkDevice, bool)>();
            if (before.Devices.Count == 0) return changes;
            foreach (NetworkDevice d in after.Devices.Where(IsSwitchLike))
            {
                NetworkDevice? old = before.DeviceByMac(d.Mac);
                if (old != null && old.Online != d.Online) changes.Add((d, d.Online));
            }

            return changes;
        }

        private static bool IsSwitchLike(NetworkDevice d) => d.Role == DeviceRole.Switch || (d.Role == DeviceRole.Gateway && d.Ports.Count > 0);

        // ---- Links and recovery inputs ----------------------------------------------------------

        private void ResolveLinks(DateTimeOffset now)
        {
            var best = new Dictionary<Guid, Resolved>();
            var online = new HashSet<Guid>(_inventory.Hardware.Where(h => _inventory.HealthOf(h) == CameraHealth.Online).Select(h => h.Id));
            foreach (ControllerRuntime rt in _consoles)
            {
                IReadOnlyDictionary<Guid, CameraPort> links = rt.Linker.Resolve(_inventory.Hardware, rt.Snapshot,
                    id => rt.Config.Devices.TryGetValue(id, out DeviceSettings? s) ? s.Port : null, now,
                    id => online.Contains(id));
                foreach (var pair in links)
                {
                    int rank = Rank(pair.Value);
                    if (!best.TryGetValue(pair.Key, out Resolved? current) || rank > current.Rank) best[pair.Key] = new Resolved(rt, pair.Value, rank);
                }

                if (_inventory.Hardware.Count > 0) rt.Linker.Forget(_inventory.Hardware.Select(h => h.Id));
            }

            _resolved = best;
        }

        private static int Rank(CameraPort link) => link.Source switch
        {
            LinkSource.Manual => 5,
            LinkSource.MacAddress or LinkSource.IpAddress when link.HasPort => 4,
            LinkSource.Remembered => 3,
            LinkSource.MacAddress or LinkSource.IpAddress when link.SwitchMac != null => 2,
            LinkSource.MacAddress or LinkSource.IpAddress => 1,
            _ => 0,
        };

        private List<RecoveryInput> BuildInputs(DateTimeOffset now)
        {
            var inputs = new List<RecoveryInput>();
            foreach (XpHardware hw in _inventory.Hardware)
            {
                _resolved.TryGetValue(hw.Id, out Resolved? r);
                ControllerRuntime? rt = r?.Controller;
                CameraPort link = r?.Link ?? CameraPort.None(hw.Id);
                NetworkDevice? sw = rt?.Snapshot.DeviceByMac(link.SwitchMac);
                DeviceSettings? settings = rt != null && rt.Config.Devices.TryGetValue(hw.Id, out DeviceSettings? s) ? s : null;
                inputs.Add(new RecoveryInput
                {
                    ControllerId = rt?.Config.Id ?? Guid.Empty,
                    Hardware = hw,
                    Health = _inventory.HealthOf(hw),
                    Link = link,
                    Switch = sw,
                    Port = link.Port != null ? sw?.Port(link.Port.Value) : null,
                    ControllerReachable = rt == null || rt.Reachable(now),
                    Mode = settings?.Mode ?? RecoveryMode.Default,
                    Policy = rt?.Config.Policy ?? RecoveryPolicy.Default,
                    SharedWithOnline = SharedWith(hw, link, rt, onlineOnly: true),
                });
            }

            return inputs;
        }

        /// <summary>Other devices powered by the same port: XProtect hardware and anything else UniFi sees there.</summary>
        private List<string> SharedWith(XpHardware hw, CameraPort link, ControllerRuntime? rt, bool onlineOnly)
        {
            var names = new List<string>();
            if (!link.HasPort) return names;
            var knownMacs = new HashSet<string>(_resolved.Values.Select(v => v.Link.ClientMac).Where(m => m != null)!);
            foreach (var other in _resolved.Values)
            {
                if (other.Link.HardwareId == hw.Id || other.Link.SwitchMac != link.SwitchMac || other.Link.Port != link.Port) continue;
                XpHardware? h = _inventory.Hardware.FirstOrDefault(x => x.Id == other.Link.HardwareId);
                if (h == null) continue;
                if (onlineOnly && _inventory.HealthOf(h) != CameraHealth.Online) continue;
                names.Add(h.Name);
            }

            if (rt != null)
            {
                bool other = rt.Snapshot.ClientsOnPort(link.SwitchMac!, link.Port!.Value).Any(c => c.Mac != link.ClientMac && !knownMacs.Contains(c.Mac));
                if (other) names.Add(OtherDevice);
            }

            return names;
        }

        // ---- Acting on decisions ----------------------------------------------------------------

        private async Task ExecuteAsync(PowerCycleCommand command, CancellationToken ct)
        {
            DateTimeOffset now = _clock();
            ControllerRuntime? rt;
            NetworkDevice? sw;
            XpHardware? hw;
            lock (_lock)
            {
                rt = _consoles.FirstOrDefault(c => c.Config.Id == command.ControllerId);
                sw = rt?.Snapshot.DeviceByMac(command.SwitchMac);
                hw = _inventory.Hardware.FirstOrDefault(h => h.Id == command.HardwareId);
                if (sw != null) _recentCycles[(sw.Mac, command.Port)] = now;
            }

            if (hw == null) return;
            string where = PortPhrase(command.Port, sw?.Name ?? command.SwitchMac);
            int max = rt?.Config.Policy.Clamped().MaxAttempts ?? 0;
            try
            {
                if (rt?.Source == null || sw == null) throw new NetworkSourceException("The network controller is not connected.");
                await rt.Source.PowerCycleAsync(sw, command.Port, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
            {
                _engine.RecordCycleFailed(hw.Id, now);
                string reason = ex is NetworkSourceException ? ex.Message : "Unexpected error: " + ex.Message;
                Activity.Add(new ActivityEntry
                {
                    At = now,
                    Kind = ActivityKind.PowerCycleFailed,
                    Title = "Power Cycle Failed",
                    Subject = hw.Name,
                    Detail = "Automatic attempt " + Count(command.Attempt) + " of " + Count(max) + ", " + Lower(where) + ". " + reason,
                    HardwareId = hw.Id,
                    SwitchName = sw?.Name,
                    Port = command.Port,
                });
                Raise(NetworkEventKind.PowerCycleFailed, command.ControllerId, hw, hw.Name, "Automatic power cycle of " + hw.Name + " failed: " + reason, command.SwitchMac);
                return;
            }

            RecoveryStatus status = _engine.StatusOf(hw.Id);
            string offline = status.OfflineSince != null ? " Offline for " + RecoveryEngine.Duration(now - status.OfflineSince.Value) + "." : string.Empty;
            Activity.Add(new ActivityEntry
            {
                At = now,
                Kind = ActivityKind.AutoPowerCycle,
                Title = "Power Cycled",
                Subject = hw.Name,
                Detail = "Automatic attempt " + Count(command.Attempt) + " of " + Count(max) + ", " + Lower(where) + "." + offline,
                HardwareId = hw.Id,
                SwitchName = sw.Name,
                Port = command.Port,
            });
            Raise(NetworkEventKind.CameraPowerCycled, command.ControllerId, hw, hw.Name,
                hw.Name + " stopped responding and was power cycled automatically (" + Lower(where) + ").", command.SwitchMac);
        }

        private void Handle(RecoveryNotice notice, DateTimeOffset now)
        {
            XpHardware? hw;
            Resolved? r = null;
            lock (_lock)
            {
                hw = notice.HardwareId == null ? null : _inventory.Hardware.FirstOrDefault(h => h.Id == notice.HardwareId);
                if (hw != null) _resolved.TryGetValue(hw.Id, out r);
            }

            string? switchName = r?.Controller.Snapshot.DeviceByMac(r.Link.SwitchMac)?.Name;
            Guid consoleId = r?.Controller.Config.Id ?? Guid.Empty;
            var entry = new ActivityEntry
            {
                At = now,
                Subject = hw?.Name ?? string.Empty,
                Detail = notice.Detail,
                HardwareId = hw?.Id,
                SwitchName = switchName,
                Port = r?.Link.Port,
            };

            switch (notice.Kind)
            {
                case NoticeKind.StoppedResponding:
                    Activity.Add(entry with { Kind = ActivityKind.StoppedResponding, Title = "Stopped Responding" });
                    break;
                case NoticeKind.RespondingAgain:
                    Activity.Add(entry with { Kind = ActivityKind.RespondingAgain, Title = "Responding Again" });
                    break;
                case NoticeKind.Waiting:
                    Activity.Add(entry with { Kind = ActivityKind.NotPowerCycled, Title = "Not Power Cycled" });
                    break;
                case NoticeKind.Recovered:
                    Activity.Add(entry with { Kind = ActivityKind.Recovered, Title = "Recovered" });
                    Raise(NetworkEventKind.CameraRecovered, consoleId, hw, entry.Subject, entry.Subject + ": " + notice.Detail, r?.Link.SwitchMac);
                    break;
                case NoticeKind.GaveUp:
                    Activity.Add(entry with { Kind = ActivityKind.RecoveryFailed, Title = "Recovery Failed" });
                    Raise(NetworkEventKind.CameraRecoveryFailed, consoleId, hw, entry.Subject, entry.Subject + ": " + notice.Detail, r?.Link.SwitchMac);
                    break;
                case NoticeKind.Outage:
                    ControllerRuntime? owner;
                    NetworkDevice? sw;
                    lock (_lock)
                    {
                        // A recorder outage spans switches: its event still needs a controller as its source.
                        string? lookup = notice.SwitchMac ?? notice.AnySwitchMac;
                        owner = (lookup == null ? null : _consoles.FirstOrDefault(c => c.Snapshot.DeviceByMac(lookup) != null)) ?? _consoles.FirstOrDefault();
                        sw = notice.SwitchMac == null ? null : owner?.Snapshot.DeviceByMac(notice.SwitchMac);
                    }

                    string subject = sw?.Name ?? "Several Switches";
                    Activity.Add(entry with { Kind = ActivityKind.ManyOffline, Title = "Many Cameras Offline", Subject = subject, SwitchName = sw?.Name, Port = null });
                    _events.Raise(new NetworkEvent(NetworkEventKind.ManyCamerasOffline, owner?.Config.Id ?? Guid.Empty, subject, notice.Detail) { SwitchMac = notice.SwitchMac });
                    break;
            }
        }

        private void Raise(NetworkEventKind kind, Guid consoleId, XpHardware? hw, string subject, string message, string? switchMac)
        {
            _events.Raise(new NetworkEvent(kind, consoleId, subject, message)
            {
                HardwareId = hw?.Id,
                CameraIds = hw?.Cameras.Where(c => c.Enabled).Select(c => c.Id).ToList() ?? new List<Guid>(),
                SwitchMac = switchMac,
            });
        }

        private (ControllerRuntime?, NetworkDevice?, NetworkPort?, List<XpHardware>, string?) FindTarget(PowerCycleRequest request, DateTimeOffset now)
        {
            string? switchMac = request.SwitchMac;
            int? portIndex = request.Port;
            if (request.HardwareId != null)
            {
                if (!_resolved.TryGetValue(request.HardwareId.Value, out Resolved? r) || !r.Link.HasPort)
                {
                    return (null, null, null, new List<XpHardware>(), "The switch port for this camera is not known. An administrator can set it in the Management Client.");
                }

                switchMac = r.Link.SwitchMac;
                portIndex = r.Link.Port;
            }

            if (switchMac == null || portIndex == null) return (null, null, null, new List<XpHardware>(), "No port was given.");
            ControllerRuntime? rt = _consoles.FirstOrDefault(c => c.Snapshot.DeviceByMac(switchMac) != null);
            NetworkDevice? sw = rt?.Snapshot.DeviceByMac(switchMac);
            NetworkPort? port = sw?.Port(portIndex.Value);
            var onPort = _resolved.Values
                .Where(v => v.Link.SwitchMac == switchMac && v.Link.Port == portIndex)
                .Select(v => _inventory.Hardware.FirstOrDefault(h => h.Id == v.Link.HardwareId))
                .Where(h => h != null)
                .Select(h => h!)
                .ToList();
            string? problem = onPort.Count == 0 ? NotXProtectPort : ManualBlock(rt, sw, port, now);
            return (rt, sw, port, onPort, problem);
        }

        /// <summary>The plugin only deals with ports that XProtect devices are on.</summary>
        public const string NotXProtectPort = "Only ports with an XProtect device on them can be power cycled here.";

        /// <summary>A device on a camera's port that is not part of XProtect. It is never named.</summary>
        public const string OtherDevice = "Another Device";

        /// <summary>Why an operator cannot power cycle this port, as a sentence; null when they can.</summary>
        private static string? ManualBlock(ControllerRuntime? rt, NetworkDevice? sw, NetworkPort? port, DateTimeOffset now)
        {
            if (rt == null || sw == null) return "The switch was not found on the network controller.";
            if (rt.Source == null || !rt.Reachable(now)) return "The network controller is not answering.";
            if (!sw.Online) return "The switch is offline.";
            if (port == null) return "The port was not found on the switch.";
            if (port.IsUplink) return "This is the switch's uplink port.";
            return port.Poe switch
            {
                PoeState.NotAvailable => "This port cannot supply power.",
                PoeState.Off => "PoE is turned off on this port in the controller's settings.",
                PoeState.Unknown => "The controller does not report this port's PoE state.",
                _ => null,
            };
        }

        // ---- The view ---------------------------------------------------------------------------

        private void Rebuild()
        {
            bool changed;
            lock (_lock)
            {
                DateTimeOffset now = _clock();
                NetworkView view = BuildView(now);
                string key = view.ToJson().Set("at", Json.Null).ToString();
                changed = key != _viewKey;
                if (changed)
                {
                    _viewKey = key;
                    _version++;
                }

                _view = view with { Version = _version, At = now };
            }

            if (changed) Changed?.Invoke(this, EventArgs.Empty);
        }

        private NetworkView BuildView(DateTimeOffset now)
        {
            var consoles = _consoles.Select(rt => new ControllerView
            {
                Id = rt.Config.Id,
                Name = rt.Config.Name,
                Address = rt.Config.Address,
                Vendor = rt.Config.Vendor,
                Status = rt.Status,
                Problem = rt.Problem,
                Version = rt.Snapshot.ApplicationVersion,
                SiteName = rt.Snapshot.SiteName,
                HasPortDetail = rt.Snapshot.HasPortDetail,
                PortDetailProblem = rt.Snapshot.PortDetailProblem,
                AutoRecovery = rt.Config.Policy.Enabled,
                OfflineDelayMinutes = (int)rt.Config.Policy.Clamped().OfflineDelay.TotalMinutes,
                StartWaitMinutes = (int)rt.Config.Policy.Clamped().StartWait.TotalMinutes,
                MaxAttempts = rt.Config.Policy.Clamped().MaxAttempts,
                AutoCyclesLastHour = _engine.AutoCyclesInLastHour(rt.Config.Id),
                LastRead = rt.LastGood,
            }).ToList();

            var hardwareOnPort = _resolved.Values.Where(v => v.Link.HasPort)
                .GroupBy(v => (v.Link.SwitchMac!, v.Link.Port!.Value))
                .ToDictionary(g => g.Key, g => g.Select(v => v.Link.HardwareId).ToList());

            // Only the UniFi switches that XProtect devices are on, and only what concerns those devices: ports
            // with something else on them are drawn as plain ports, without names, clients or power figures.
            var xprotectSwitches = new HashSet<string>(_resolved.Values.Where(v => v.Link.SwitchMac != null).Select(v => v.Link.SwitchMac!));
            var switches = new List<SwitchView>();
            var allSwitches = new List<SwitchRef>();
            foreach (ControllerRuntime rt in _consoles)
            {
                foreach (NetworkDevice d in rt.Snapshot.Devices.Where(IsSwitchLike))
                {
                    allSwitches.Add(new SwitchRef(d.Mac, d.Name, rt.Config.Id));
                    if (!xprotectSwitches.Contains(d.Mac)) continue;
                    switches.Add(new SwitchView
                    {
                        Mac = d.Mac,
                        ControllerId = rt.Config.Id,
                        Name = d.Name,
                        Model = d.Model,
                        Ip = d.Ip,
                        Role = d.Role,
                        Online = d.Online,
                        State = d.State,
                        Firmware = d.Firmware,
                        UptimeSeconds = d.UptimeSeconds,
                        // Totals for the whole switch only: other devices' power is counted but never itemized or named.
                        PoeUsedWatts = d.PoeUsedWatts,
                        PoeBudgetWatts = d.PoeBudgetWatts,
                        Ports = d.Ports.Select(p =>
                        {
                            List<Guid> hardware = hardwareOnPort.TryGetValue((d.Mac, p.Index), out var hw) ? hw : new List<Guid>();
                            string plain = "Port " + p.Index.ToString(CultureInfo.InvariantCulture);
                            if (hardware.Count == 0)
                            {
                                return new PortView
                                {
                                    Index = p.Index,
                                    Name = plain,
                                    Link = p.Link,
                                    MaxSpeedMbps = p.MaxSpeedMbps,
                                    Connector = p.Connector,
                                    IsUplink = p.IsUplink,
                                    Downstream = p.DownstreamDeviceName != null && rt.Snapshot.Devices.Any(x => x.Name == p.DownstreamDeviceName && xprotectSwitches.Contains(x.Mac)) ? p.DownstreamDeviceName : null,
                                    CannotPowerCycle = NotXProtectPort,
                                };
                            }

                            return new PortView
                            {
                                Index = p.Index,
                                Name = p.Name,
                                Link = p.Link,
                                SpeedMbps = p.SpeedMbps,
                                MaxSpeedMbps = p.MaxSpeedMbps,
                                Connector = p.Connector,
                                Poe = p.Poe,
                                PoeStandard = p.PoeStandard,
                                PoeWatts = p.PoeWatts,
                                IsUplink = p.IsUplink,
                                Hardware = hardware,
                                CannotPowerCycle = ManualBlock(rt, d, p, now),
                            };
                        }).ToList(),
                    });
                }
            }
            var devices = new List<DeviceView>();
            foreach (XpHardware hw in _inventory.Hardware)
            {
                _resolved.TryGetValue(hw.Id, out Resolved? r);
                CameraPort link = r?.Link ?? CameraPort.None(hw.Id);
                NetworkDevice? sw = r?.Controller.Snapshot.DeviceByMac(link.SwitchMac);
                NetworkPort? port = link.Port != null ? sw?.Port(link.Port.Value) : null;
                RecoveryStatus status = _engine.StatusOf(hw.Id);
                DeviceSettings? settings = r != null && r.Controller.Config.Devices.TryGetValue(hw.Id, out DeviceSettings? s) ? s : null;
                bool auto = settings?.Mode == RecoveryMode.On || ((settings?.Mode ?? RecoveryMode.Default) == RecoveryMode.Default && (r?.Controller.Config.Policy.Enabled ?? false));
                string? cannot = !link.HasPort
                    ? (link.Wireless ? "The camera is on Wi-Fi." : "The switch port for this camera is not known.")
                    : ManualBlock(r!.Controller, sw, port, now);
                devices.Add(new DeviceView
                {
                    Id = hw.Id,
                    Name = hw.Name,
                    Model = hw.Model,
                    Ip = hw.Ip ?? hw.Host,
                    Mac = Mac.Normalize(hw.Mac) ?? link.ClientMac,
                    Recorder = hw.RecordingServerName,
                    Cameras = hw.Cameras.Select(c => new CameraView(c.Id, c.Name, c.Enabled ? _inventory.HealthOf(c.Id) : CameraHealth.Disabled)).ToList(),
                    Health = _inventory.HealthOf(hw),
                    ControllerId = r?.Controller.Config.Id,
                    SwitchMac = link.SwitchMac,
                    SwitchName = sw?.Name,
                    Port = link.Port,
                    LinkSource = link.Source,
                    LastSeen = link.LastSeen,
                    Wireless = link.Wireless,
                    Phase = status.Phase,
                    OfflineSince = status.OfflineSince,
                    Attempts = status.Attempts,
                    LastCycleAt = status.LastCycleAt,
                    LastCycleManual = status.LastCycleManual,
                    NextActionAt = status.NextActionAt,
                    Blocked = status.Phase == RecoveryPhase.Online ? null : (auto ? status.Blocked : "Auto Recovery Off"),
                    AutoRecovery = auto,
                    Mode = settings?.Mode ?? RecoveryMode.Default,
                    CannotPowerCycle = cannot,
                    SharedWith = SharedWith(hw, link, r?.Controller, onlineOnly: false),
                });
            }

            return new NetworkView
            {
                Controllers = consoles,
                Switches = switches.OrderBy(s => OrderOf(s.Mac)).ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList(),
                AllSwitches = allSwitches.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList(),
                Devices = devices.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList(),
                Activity = Activity.Recent(200),
            };
        }

        // ---- Recovery memory on disk ------------------------------------------------------------

        private string? RecoveryFile => _dataFolder == null ? null : Path.Combine(_dataFolder, "recovery.json");

        private void LoadRecoveryMemory()
        {
            string? file = RecoveryFile;
            if (file == null || !File.Exists(file)) return;
            try
            {
                string text = File.ReadAllText(file, Encoding.UTF8);
                _engine.ImportMemory(Json.Parse(text), _clock());
                _savedRecovery = text;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is FormatException)
            {
                // Start without memory: cameras already offline are then not counted as going offline together.
            }
        }

        /// <summary>Saves what the recovery engine knows when it changed, so a restart carries on where it left off.</summary>
        private void SaveRecoveryMemory()
        {
            string? file = RecoveryFile;
            if (file == null) return;
            string text = _engine.ExportMemory().ToString();
            if (text == _savedRecovery) return;
            try
            {
                Directory.CreateDirectory(_dataFolder!);
                string temp = file + ".tmp";
                File.WriteAllText(temp, text, Encoding.UTF8);
                if (File.Exists(file)) File.Delete(file);
                File.Move(temp, file);
                _savedRecovery = text;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // Tried again on the next decision.
            }
        }

        // ---- Link memory on disk ----------------------------------------------------------------

        private void LoadLinkMemory(ControllerRuntime rt)
        {
            string? file = LinkFile(rt.Config.Id);
            if (file == null || !File.Exists(file)) return;
            try
            {
                rt.Linker.ImportMemory(Json.Parse(File.ReadAllText(file, Encoding.UTF8)));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is FormatException)
            {
                // Start without memory; ports are learned again from UniFi.
            }
        }

        private void SaveLinkMemory()
        {
            List<ControllerRuntime> list;
            lock (_lock) list = _consoles.Where(c => c.Linker.MemoryChanged).ToList();
            foreach (ControllerRuntime rt in list)
            {
                string? file = LinkFile(rt.Config.Id);
                if (file == null) continue;
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    string temp = file + ".tmp";
                    File.WriteAllText(temp, rt.Linker.ExportMemory().ToString(), Encoding.UTF8);
                    if (File.Exists(file)) File.Delete(file);
                    File.Move(temp, file);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                }
            }
        }

        /// <summary>
        /// The order people arranged the switches in on the Switches page, the same for everyone. Switches not in
        /// the list (new ones) follow, by name.
        /// </summary>
        public IReadOnlyList<string> SwitchOrder
        {
            get
            {
                lock (_lock) return _switchOrder.ToList();
            }
        }

        public void SetSwitchOrder(IEnumerable<string> macs)
        {
            var order = macs.Select(Mac.Normalize).Where(m => m != null).Select(m => m!).Distinct().ToList();
            lock (_lock) _switchOrder = order;
            if (_dataFolder != null)
            {
                try
                {
                    Directory.CreateDirectory(_dataFolder);
                    var arr = Json.Arr();
                    foreach (string mac in order) arr.Add(Json.Str(mac));
                    string file = Path.Combine(_dataFolder, "switch-order.json");
                    File.WriteAllText(file + ".tmp", arr.ToString(), Encoding.UTF8);
                    if (File.Exists(file)) File.Delete(file);
                    File.Move(file + ".tmp", file);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // The order still applies until the Event Server restarts.
                }
            }

            Rebuild();
        }

        private void LoadSwitchOrder()
        {
            string? file = _dataFolder == null ? null : Path.Combine(_dataFolder, "switch-order.json");
            if (file == null || !File.Exists(file)) return;
            try
            {
                _switchOrder = Json.Parse(File.ReadAllText(file, Encoding.UTF8)).Items.Select(i => Mac.Normalize(i.Text)).Where(m => m != null).Select(m => m!).ToList();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is FormatException)
            {
                _switchOrder = new List<string>();
            }
        }

        private int OrderOf(string mac)
        {
            int i = _switchOrder.IndexOf(mac);
            return i < 0 ? int.MaxValue : i;
        }

        private string? LinkFile(Guid consoleId) => _dataFolder == null ? null : Path.Combine(_dataFolder, "links-" + consoleId.ToString("N") + ".json");

        private static string PortPhrase(int port, string switchName) => "Port " + port.ToString(CultureInfo.InvariantCulture) + " on " + switchName;

        private static string Count(int n) => n.ToString(CultureInfo.InvariantCulture);

        /// <summary>"Port 3 on Warehouse East" becomes "port 3 on Warehouse East" inside a sentence; names keep their case.</summary>
        private static string Lower(string phrase) => phrase.Length == 0 ? phrase : char.ToLowerInvariant(phrase[0]) + phrase.Substring(1);

        private sealed record Resolved(ControllerRuntime Controller, CameraPort Link, int Rank);

        private sealed class ControllerRuntime
        {
            public ControllerRuntime(ControllerConfig config)
            {
                Config = config;
            }

            public ControllerConfig Config { get; set; }

            public INetworkSource? Source { get; set; }

            public NetworkSnapshot Snapshot { get; set; } = NetworkSnapshot.Empty;

            public DateTimeOffset? LastGood { get; set; }

            public string? Problem { get; set; }

            public ControllerStatus Status { get; set; } = ControllerStatus.Connecting;

            public int Failures { get; set; }

            public bool ReportedUnreachable { get; set; }

            public PortLinker Linker { get; } = new PortLinker();

            public bool Reachable(DateTimeOffset now) => LastGood != null && now - LastGood.Value <= StaleAfter;
        }
    }
}
