using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Input;
using NetworkCentral.Core.Activity;
using NetworkCentral.Core.Cameras;
using NetworkCentral.Core.Layout;
using NetworkCentral.Core.Network;
using NetworkCentral.Core.Protocol;
using NetworkCentral.Core.Recovery;
using NetworkCentral.Core.Text;

namespace NetworkCentral.Ui.ViewModels
{
    /// <summary>The Overview: how many cameras are fine, the one thing that needs a response, and the switches.</summary>
    public sealed class OverviewViewModel : ObservableObject
    {
        private readonly ShellViewModel _shell;

        public OverviewViewModel(ShellViewModel shell)
        {
            _shell = shell;
            PowerCycleLead = new RelayCommand(() => { if (Lead != null) _shell.AskPowerCycle(Lead.Device); });
            OpenLead = new RelayCommand(() => { if (Lead != null) _shell.ShowCamera(Lead.Id); });
            SeeAll = new RelayCommand(() => _shell.ShowCameras(attentionOnly: true));
        }

        public string Headline { get; private set; } = string.Empty;

        public string Subline { get; private set; } = string.Empty;

        public DeviceRow? Lead { get; private set; }

        public bool HasLead => Lead != null;

        public bool LeadCanPowerCycle { get; private set; }

        public string LeadHint { get; private set; } = string.Empty;

        public IReadOnlyList<DeviceRow> Others { get; private set; } = Array.Empty<DeviceRow>();

        public bool HasOthers => Others.Count > 0;

        public string SeeAllText { get; private set; } = string.Empty;

        public bool HasSeeAll => SeeAllText.Length > 0;

        public bool AllWell { get; private set; }

        public string QuietDetail { get; private set; } = string.Empty;

        public IReadOnlyList<SwitchRow> Switches { get; private set; } = Array.Empty<SwitchRow>();

        public bool HasSwitches => Switches.Count > 0;

        public bool NoController { get; private set; }

        public string ControllerProblemTitle { get; private set; } = string.Empty;

        public string ControllerProblemDetail { get; private set; } = string.Empty;

        public bool HasControllerProblem => ControllerProblemTitle.Length > 0;

        public ICommand PowerCycleLead { get; }

        public ICommand OpenLead { get; }

        public ICommand SeeAll { get; }

        public void Apply(NetworkView view, DateTimeOffset now)
        {
            NoController = view.Controllers.Count == 0;
            ControllerView? broken = view.Controllers.FirstOrDefault(c => c.Status == ControllerStatus.Problem);
            ControllerProblemTitle = broken == null ? string.Empty : (view.Controllers.Count > 1 ? broken.Name + " Is Not Answering" : "Network Controller Not Answering");
            ControllerProblemDetail = broken == null ? string.Empty : (broken.Problem ?? string.Empty) + " Cameras are not power cycled until it answers.";

            var cameras = view.Devices.Where(d => d.Health != CameraHealth.Disabled).ToList();
            var rows = cameras.Select(d => new DeviceRow(d, view, now, r => _shell.ShowCamera(r.Id))).ToList();
            var attention = rows.Where(r => r.NeedsAttention && r.Severity < 5).OrderBy(r => r.Severity).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            int offline = cameras.Count(d => d.Health == CameraHealth.Offline);

            Headline = cameras.Count == 0 ? "No Cameras Yet"
                : offline == 0 ? (cameras.Count == 1 ? "The Camera Is Online" : "All " + cameras.Count.ToString(CultureInfo.InvariantCulture) + " Cameras Online")
                : Phrases.Plural(offline, "Camera") + " Offline";

            var parts = new List<string>();
            int switches = view.Switches.Count;
            if (switches > 0) parts.Add(Phrases.Plural(switches, "Switch").Replace("Switchs", "Switches"));
            double watts = view.Switches.Sum(s => s.PoeWatts);
            if (watts > 0) parts.Add(Phrases.Watts(watts) + " to Cameras");
            ControllerView? first = view.Controllers.FirstOrDefault();
            if (first != null) parts.Add(first.AutoRecovery ? "Automatic Recovery On" : "Automatic Recovery Off");
            Subline = string.Join(" · ", parts);

            Lead = attention.FirstOrDefault();
            LeadCanPowerCycle = Lead != null && Lead.Device.CanPowerCycle && _shell.MayPowerCycle;
            LeadHint = Lead == null ? string.Empty : !_shell.MayPowerCycle ? "You do not have permission to power cycle ports." : Lead.Device.CannotPowerCycle ?? string.Empty;
            Others = attention.Skip(1).Take(4).ToList();
            SeeAllText = attention.Count > 5 ? "See All " + attention.Count.ToString(CultureInfo.InvariantCulture) : string.Empty;
            AllWell = Lead == null && !NoController;
            QuietDetail = first == null ? string.Empty
                : first.AutoRecovery
                    ? "A camera that stops responding is power cycled after " + Phrases.Plural(Math.Max(1, first.OfflineDelayMinutes), "minute") + ", up to " + Phrases.Plural(Math.Max(1, first.MaxAttempts), "time") + "."
                    : "Automatic recovery is off. Operators can still power cycle a camera from here or from its view.";

            Switches = view.Switches.Select(s => new SwitchRow(s, view, r => _shell.ShowSwitch(r.Mac, null))).ToList();
            RaiseAll();
        }
    }

    /// <summary>Cameras: a filtered list on the left, the chosen camera on the right.</summary>
    public sealed class CamerasViewModel : ObservableObject
    {
        /// <summary>The camera list's columns: Camera fills, the others are dragged by their left edge.</summary>
        public ColumnLayout Columns { get; } = new ColumnLayout("Cameras", 120,
            Array.Empty<ColumnSpec>(),
            new[] { new ColumnSpec("Where", 210, 110, 480), new ColumnSpec("PoE", 70, 50, 200), new ColumnSpec("Status", 160, 130, 320) });

        private static readonly string[] FilterNames = { "All Cameras", "Needs Attention", "Offline", "No Port Found", "Auto Recovery Off" };
        private readonly ShellViewModel _shell;
        private NetworkView _view = NetworkView.Empty;
        private DateTimeOffset _now;
        private int _filter;
        private string _search = string.Empty;
        private Guid? _selectedId;

        public CamerasViewModel(ShellViewModel shell)
        {
            _shell = shell;
            PowerCycle = new RelayCommand(() => { if (Selected != null) _shell.AskPowerCycle(Selected.Device); });
        }

        public IReadOnlyList<string> Filters => FilterNames;

        public int SelectedFilterIndex
        {
            get => _filter;
            set
            {
                if (Set(ref _filter, value)) Rebuild();
            }
        }

        public string SearchText
        {
            get => _search;
            set
            {
                if (Set(ref _search, value ?? string.Empty)) Rebuild();
            }
        }

        public string Summary { get; private set; } = string.Empty;

        public IReadOnlyList<DeviceRow> Rows { get; private set; } = Array.Empty<DeviceRow>();

        public bool IsEmpty => Rows.Count == 0;

        public DeviceRow? Selected { get; private set; }

        public bool HasSelection => Selected != null;

        public string Subtitle { get; private set; } = string.Empty;

        public IReadOnlyList<Fact> Facts { get; private set; } = Array.Empty<Fact>();

        public bool CanPowerCycle { get; private set; }

        public bool ShowPowerCycle => _shell.MayPowerCycle;

        public string PowerCycleHint { get; private set; } = string.Empty;

        public bool HasPowerCycleHint => PowerCycleHint.Length > 0;

        public IReadOnlyList<ActivityRow> RecentActivity { get; private set; } = Array.Empty<ActivityRow>();

        public bool HasRecentActivity => RecentActivity.Count > 0;

        public ICommand PowerCycle { get; }

        public void Apply(NetworkView view, DateTimeOffset now)
        {
            _view = view;
            _now = now;
            Rebuild();
        }

        public void Select(Guid hardwareId)
        {
            _selectedId = hardwareId;
            if (Rows.All(r => r.Id != hardwareId))
            {
                // Make sure the camera is in the list, whatever filter was on.
                _filter = 0;
                _search = string.Empty;
                Raise(nameof(SelectedFilterIndex));
                Raise(nameof(SearchText));
            }

            Rebuild();
        }

        public void ShowAttention()
        {
            _filter = 1;
            _search = string.Empty;
            Raise(nameof(SelectedFilterIndex));
            Raise(nameof(SearchText));
            _selectedId = null;
            Rebuild();
        }

        private void Rebuild()
        {
            var all = _view.Devices.Select(d => new DeviceRow(d, _view, _now, r => Select(r.Id)) { Columns = Columns }).ToList();
            IEnumerable<DeviceRow> rows = _filter switch
            {
                1 => all.Where(r => r.NeedsAttention).OrderBy(r => r.Severity),
                2 => all.Where(r => r.Device.Health == CameraHealth.Offline),
                3 => all.Where(r => r.Device.Port == null),
                4 => all.Where(r => !r.Device.AutoRecovery),
                _ => all,
            };
            if (_search.Trim().Length > 0)
            {
                string s = _search.Trim();
                rows = rows.Where(r => Contains(r.Name, s) || Contains(r.Where, s) || Contains(r.Model, s) || Contains(r.Device.Ip, s) || Contains(r.Device.Mac, s));
            }

            Rows = rows.ToList();
            int offline = _view.Devices.Count(d => d.Health == CameraHealth.Offline);
            Summary = Phrases.Plural(_view.Devices.Count, "Camera") + (offline > 0 ? " · " + offline.ToString(CultureInfo.InvariantCulture) + " Offline" : string.Empty);

            DeviceRow? selected = Rows.FirstOrDefault(r => r.Id == _selectedId) ?? Rows.FirstOrDefault();
            _selectedId = selected?.Id;
            foreach (DeviceRow r in Rows) r.IsSelected = r == selected;
            Selected = selected;
            BuildDetail();
            RaiseAll();
        }

        private void BuildDetail()
        {
            if (Selected == null)
            {
                Facts = Array.Empty<Fact>();
                RecentActivity = Array.Empty<ActivityRow>();
                Subtitle = string.Empty;
                PowerCycleHint = string.Empty;
                return;
            }

            DeviceView d = Selected.Device;
            Subtitle = string.Join(" · ", new[] { d.Model, d.Ip }.Where(x => !string.IsNullOrEmpty(x)));
            SwitchView? sw = _view.Switch(d.SwitchMac);
            PortView? port = d.Port != null ? sw?.Port(d.Port.Value) : null;
            var facts = new List<Fact>
            {
                new Fact("Switch", d.Wireless ? "Wi-Fi" : d.SwitchName ?? "Not Found"),
                new Fact("Port", d.Port != null ? d.Port.Value.ToString(CultureInfo.InvariantCulture) + (port != null && port.Name != "Port " + port.Index.ToString(CultureInfo.InvariantCulture) ? " · " + port.Name : string.Empty) : "Unknown"),
            };
            if (port != null)
            {
                facts.Add(new Fact("Link", port.Link == LinkState.Up ? Phrases.Speed(port.SpeedMbps) : "No Link"));
                facts.Add(new Fact("PoE", Phrases.Poe(port)));
            }

            facts.Add(new Fact("Found By", Phrases.Found(d.LinkSource) + (d.LinkSource == Core.Linking.LinkSource.Remembered && d.LastSeen != null ? ", " + Phrases.Ago(d.LastSeen.Value, _now).ToLowerInvariant() : string.Empty)));
            if (!string.IsNullOrEmpty(d.Mac)) facts.Add(new Fact("MAC Address", d.Mac!.ToUpperInvariant()));
            if (d.Cameras.Count > 1)
            {
                int on = d.Cameras.Count(c => c.Health == CameraHealth.Online);
                facts.Add(new Fact("Channels", d.Cameras.Count.ToString(CultureInfo.InvariantCulture) + " (" + on.ToString(CultureInfo.InvariantCulture) + " Responding)"));
            }

            facts.Add(new Fact("Recorder", d.Recorder));
            facts.Add(new Fact("Auto Recovery", d.AutoRecovery ? (d.Mode == RecoveryMode.On ? "On for This Camera" : "On") : "Off"));
            if (d.SharedWith.Count > 0) facts.Add(new Fact("Port Shared With", string.Join(", ", d.SharedWith)));
            Facts = facts;

            CanPowerCycle = d.CanPowerCycle && _shell.MayPowerCycle;
            PowerCycleHint = !_shell.MayPowerCycle ? string.Empty : d.CannotPowerCycle ?? string.Empty;
            RecentActivity = _view.Activity.Where(a => a.HardwareId == d.Id).Take(4).Select(a => new ActivityRow(a, _now)).ToList();
        }

        private static bool Contains(string? text, string part) => text != null && text.IndexOf(part, StringComparison.CurrentCultureIgnoreCase) >= 0;
    }

    /// <summary>Switches: the list on the left; the chosen switch drawn port by port on the right.</summary>
    public sealed class SwitchesViewModel : ObservableObject
    {
        /// <summary>The port list's columns: Port by its right edge, Camera fills, the rest by their left edge.</summary>
        public ColumnLayout Columns { get; } = new ColumnLayout("Ports", 120,
            new[] { new ColumnSpec("Port", 64, 44, 160) },
            new[] { new ColumnSpec("Link", 110, 60, 300), new ColumnSpec("PoE", 90, 50, 250), new ColumnSpec("Status", 160, 130, 320) });

        private readonly ShellViewModel _shell;
        private NetworkView _view = NetworkView.Empty;
        private DateTimeOffset _now;
        private string? _selectedMac;
        private int? _selectedPort;
        private List<string>? _localOrder;
        private int _dropIndex = -1;

        public SwitchesViewModel(ShellViewModel shell)
        {
            _shell = shell;
            PowerCycle = new RelayCommand(() =>
            {
                if (Selected == null || SelectedPort == null) return;
                var devices = SelectedPort.Hardware.Select(h => _view.Device(h)?.Name).Where(n => n != null).Select(n => n!).ToList();
                _shell.AskPowerCycle(Selected.Switch, SelectedPort, devices);
            });
            OpenDevice = new RelayCommand(() =>
            {
                Guid? first = SelectedPort?.Hardware.FirstOrDefault();
                if (first != null && first != Guid.Empty) _shell.ShowCamera(first.Value);
            });
        }

        public IReadOnlyList<SwitchRow> Switches { get; private set; } = Array.Empty<SwitchRow>();

        public bool IsEmpty => Switches.Count == 0;

        public SwitchRow? Selected { get; private set; }

        public bool HasSelection => Selected != null;

        public string Subtitle { get; private set; } = string.Empty;

        /// <summary>The ports in blocks laid out as on the hardware.</summary>
        public IReadOnlyList<TileBlock> Blocks { get; private set; } = Array.Empty<TileBlock>();

        /// <summary>Whether the signed-in user may drag the switches into a new order (it is the same for everyone).</summary>
        public bool MayArrange => _shell.MayArrange;

        public IReadOnlyList<PortRow> Ports { get; private set; } = Array.Empty<PortRow>();

        public PortView? SelectedPort { get; private set; }

        public bool HasPort => SelectedPort != null;

        /// <summary>Shown when UniFi says which switch the cameras are on but not which ports.</summary>
        public bool NoPortsKnown => Selected != null && Ports.Count == 0;

        public string PortTitle { get; private set; } = string.Empty;

        /// <summary>Width of the PoE meter in the switch header, in pixels.</summary>
        public const double PoeBarWidth = 240;

        /// <summary>The switch reports how much power it delivers over PoE.</summary>
        public bool HasPoe { get; private set; }

        /// <summary>The switch also reports its PoE budget, so the meter can show a share of it.</summary>
        public bool HasPoeBudget { get; private set; }

        public double PoeCameraWidth { get; private set; }

        public double PoeOtherWidth { get; private set; }

        /// <summary>"112 W of 400 W · 28%", or "52.0 W in Use" when the budget is unknown.</summary>
        public string PoeText { get; private set; } = string.Empty;

        /// <summary>"Cameras 45.9 W · Other Devices 66.5 W". Other devices are only ever a total, never named.</summary>
        public string PoeDetail { get; private set; } = string.Empty;

        /// <summary>Neutral normally; amber from 85% of the budget and red from 95%, when ports may be refused power.</summary>
        public System.Windows.Media.Brush PoeBrush { get; private set; } = Palette.TextSecondary;

        /// <summary>"+ 1 More" when several XProtect devices share the picked port; never cut short like the name.</summary>
        public string PortMore { get; private set; } = string.Empty;

        /// <summary>Every XProtect device on the picked port, one per line, for the title's tooltip.</summary>
        public string PortNames { get; private set; } = string.Empty;

        /// <summary>Moves the selected switch one place up (-1) or down (+1) and saves the order.</summary>
        public void MoveSelected(int step)
        {
            if (Selected == null || !MayArrange) return;
            int index = -1;
            for (int i = 0; i < Switches.Count; i++)
            {
                if (Switches[i].Mac == Selected.Mac) index = i;
            }

            int target = index + step;
            if (index < 0 || target < 0 || target >= Switches.Count) return;
            // Move counts positions before the switch is taken out, so a move down skips one more.
            Move(Selected.Mac, step > 0 ? target + 1 : target);
        }

        public bool CanPowerCycle { get; private set; }

        public bool ShowPowerCycle => _shell.MayPowerCycle;

        public string PowerCycleHint { get; private set; } = string.Empty;

        public bool HasPowerCycleHint => PowerCycleHint.Length > 0;

        public bool PortHasCamera { get; private set; }

        public ICommand PowerCycle { get; }

        public ICommand OpenDevice { get; }

        public void Apply(NetworkView view, DateTimeOffset now)
        {
            _view = view;
            _now = now;
            if (_localOrder != null && view.Switches.Select(s => s.Mac).SequenceEqual(_localOrder)) _localOrder = null;
            Rebuild();
        }

        /// <summary>Shows where a dragged switch would land: before the switch at this position, or at the end.</summary>
        public void ShowDropAt(int index)
        {
            if (index == _dropIndex) return;
            _dropIndex = index;
            for (int i = 0; i < Switches.Count; i++)
            {
                Switches[i].DropBefore = i == index;
                Switches[i].DropAfter = i == Switches.Count - 1 && index >= Switches.Count;
            }
        }

        public void ClearDrop() => ShowDropAt(-1);

        /// <summary>Moves a switch to a new position and saves the order for everyone.</summary>
        public async void Move(string mac, int toIndex)
        {
            // async void: nothing may escape, or it takes the Smart Client down with it.
            List<string>? order = null;
            bool saved = false;
            try
            {
                ClearDrop();
                order = Switches.Select(s => s.Mac).ToList();
                int from = order.IndexOf(mac);
                if (from < 0) return;
                order.RemoveAt(from);
                if (toIndex > from) toIndex--;
                toIndex = Math.Max(0, Math.Min(order.Count, toIndex));
                order.Insert(toIndex, mac);
                if (order.SequenceEqual(Switches.Select(s => s.Mac))) return;

                _localOrder = order;
                Rebuild();
                saved = await _shell.SaveSwitchOrderAsync(order);
            }
            catch (Exception)
            {
                saved = false;
            }

            if (!saved && order != null && _localOrder == order)
            {
                // The Event Server did not take it; show the order everyone else sees.
                try
                {
                    _localOrder = null;
                    Rebuild();
                }
                catch (Exception)
                {
                    // Leave the list as it is; the next view from the Event Server rebuilds it.
                }
            }
        }

        public void Select(string mac, int? port)
        {
            if (_selectedMac != mac) _selectedPort = null;
            _selectedMac = mac;
            if (port != null) _selectedPort = port;
            Rebuild();
        }

        private void SelectPort(int index)
        {
            _selectedPort = index;
            Rebuild();
        }

        private void Rebuild()
        {
            IEnumerable<SwitchView> ordered = _localOrder == null ? _view.Switches
                : _view.Switches.OrderBy(s => _localOrder.IndexOf(s.Mac) is int i && i >= 0 ? i : int.MaxValue);
            var list = ordered.ToList();
            if (Switches.Count == list.Count && Switches.Select(r => r.Mac).SequenceEqual(list.Select(s => s.Mac)))
            {
                // Same switches in the same order: refresh the rows the list already shows.
                for (int i = 0; i < list.Count; i++) Switches[i].Update(list[i], _view);
            }
            else
            {
                Switches = list.Select(s => new SwitchRow(s, _view, r => Select(r.Mac, null))).ToList();
                _dropIndex = -1;
            }

            Selected = Switches.FirstOrDefault(s => s.Mac == _selectedMac) ?? Switches.FirstOrDefault(s => s.Switch.Role == DeviceRole.Switch) ?? Switches.FirstOrDefault();
            _selectedMac = Selected?.Mac;
            foreach (SwitchRow r in Switches) r.IsSelected = r == Selected;

            if (Selected == null)
            {
                Blocks = Array.Empty<TileBlock>();
                Ports = Array.Empty<PortRow>();
                SelectedPort = null;
                RaiseAll();
                return;
            }

            SwitchView sw = Selected.Switch;
            Subtitle = string.Join(" · ", new[] { sw.Model, sw.Ip, sw.Online ? Phrases.Uptime(sw.UptimeSeconds) : sw.State }
                .Where(x => !string.IsNullOrEmpty(x)));
            BuildPoe(sw);

            // Lay the ports out the way this model has them: blocks, rows and SFP cages as on the hardware.
            var ports = sw.Ports.OrderBy(p => p.Index).ToList();
            var byIndex = ports.ToDictionary(p => p.Index);
            var layout = PortLayout.For(sw.Model, ports.Select(p => (p.Index, p.Connector.StartsWith("SFP", StringComparison.OrdinalIgnoreCase))));
            var blocks = new List<TileBlock>();
            foreach (PortBlock b in layout)
            {
                // A block whose whole top row is empty (a gateway's WAN port) sits low, as on the hardware.
                bool low = b.Rows == 2 && Enumerable.Range(0, b.Columns).All(c => b.Cells[c] == null);
                IEnumerable<int?> cells = low ? b.Cells.Skip(b.Columns) : b.Cells;
                var tiles = cells.Select(c => c != null && byIndex.TryGetValue(c.Value, out PortView? pv)
                    ? new PortTile(pv, _view, t => SelectPort(t.Port!.Index))
                    : PortTile.Blank()).ToList();
                blocks.Add(new TileBlock(low ? 1 : b.Rows, b.Columns, tiles, low, blocks.Count == 0 ? 0 : b.IsSfp ? 22 : 12));
            }

            Blocks = blocks;

            var xprotectPorts = ports.Where(p => p.Hardware.Count > 0).ToList();
            Ports = xprotectPorts.Select(p => new PortRow(p, _view, r => SelectPort(r.Port.Index)) { Columns = Columns }).ToList();
            SelectedPort = xprotectPorts.FirstOrDefault(p => p.Index == _selectedPort)
                ?? xprotectPorts.FirstOrDefault(p => p.Hardware.Any(h => _view.Device(h)?.Health == CameraHealth.Offline))
                ?? xprotectPorts.FirstOrDefault();
            _selectedPort = SelectedPort?.Index;
            foreach (PortTile t in Blocks.SelectMany(b => b.Tiles)) t.IsSelected = t.Port != null && t.Port.Index == _selectedPort;
            foreach (PortRow r in Ports) r.IsSelected = r.Port.Index == _selectedPort;
            BuildPortDetail(sw);
            RaiseAll();
        }

        private void BuildPoe(SwitchView sw)
        {
            double? used = sw.PoeUsedWatts;
            double? budget = sw.PoeBudgetWatts;
            HasPoe = used != null;
            HasPoeBudget = HasPoe && budget > 0;
            PoeCameraWidth = PoeOtherWidth = 0;
            PoeText = PoeDetail = string.Empty;
            PoeBrush = Palette.TextSecondary;
            if (used == null) return;

            double cameras = Math.Min(sw.PoeWatts, used.Value);
            double others = Math.Max(0, used.Value - cameras);
            PoeDetail = others >= 0.05 ? "Cameras " + Phrases.Watts(cameras) + " · Other Devices " + Phrases.Watts(others) : "All to Cameras";
            if (!HasPoeBudget)
            {
                PoeText = Phrases.Watts(used) + " in Use";
                return;
            }

            double share = used.Value / budget!.Value;
            string budgetText = budget.Value == Math.Round(budget.Value) ? budget.Value.ToString("0", CultureInfo.InvariantCulture) + " W" : Phrases.Watts(budget);
            PoeText = Phrases.Watts(used) + " of " + budgetText + " · " + Math.Round(share * 100).ToString(CultureInfo.InvariantCulture) + "%";
            PoeBrush = share >= 0.95 ? Palette.AlarmText : share >= 0.85 ? Palette.WarnText : Palette.TextSecondary;
            PoeCameraWidth = Math.Round(PoeBarWidth * Math.Min(1, cameras / budget.Value));
            PoeOtherWidth = Math.Round(Math.Min(PoeBarWidth - PoeCameraWidth, PoeBarWidth * others / budget.Value));
        }

        private void BuildPortDetail(SwitchView sw)
        {
            PortView? p = SelectedPort;
            if (p == null) return;

            var devices = p.Hardware.Select(h => _view.Device(h)).Where(d => d != null).Select(d => d!).ToList();
            PortHasCamera = devices.Count > 0;
            // One name on the line; the rest are counted (the list below names them all).
            string first = devices.Count > 0 ? devices[0].Name : string.Empty;
            PortTitle = "Port " + p.Index.ToString(CultureInfo.InvariantCulture) + " · " + first;
            PortMore = devices.Count > 1 ? "+ " + (devices.Count - 1).ToString(CultureInfo.InvariantCulture) + " More" : string.Empty;
            PortNames = string.Join(Environment.NewLine, devices.Select(d => d.Name));
            CanPowerCycle = p.CanPowerCycle && _shell.MayPowerCycle;
            PowerCycleHint = !_shell.MayPowerCycle ? string.Empty : p.CannotPowerCycle ?? string.Empty;
        }
    }

    /// <summary>Activity: everything the plugin did and saw, newest first.</summary>
    public sealed class ActivityViewModel : ObservableObject
    {
        /// <summary>The activity list's columns: When and What by their right edge, Details fills, By by its left edge.</summary>
        public ColumnLayout Columns { get; } = new ColumnLayout("Activity", 160,
            new[] { new ColumnSpec("When", 160, 90, 400), new ColumnSpec("What", 260, 120, 600) },
            new[] { new ColumnSpec("By", 130, 60, 400) });

        private static readonly string[] FilterNames = { "All Activity", "Power Cycles", "Problems", "Switches and Controllers" };
        private NetworkView _view = NetworkView.Empty;
        private DateTimeOffset _now;
        private int _filter;

        public IReadOnlyList<string> Filters => FilterNames;

        public int SelectedFilterIndex
        {
            get => _filter;
            set
            {
                if (Set(ref _filter, value)) Rebuild();
            }
        }

        public IReadOnlyList<ActivityRow> Rows { get; private set; } = Array.Empty<ActivityRow>();

        public bool IsEmpty => Rows.Count == 0;

        public void Apply(NetworkView view, DateTimeOffset now)
        {
            _view = view;
            _now = now;
            Rebuild();
        }

        private void Rebuild()
        {
            IEnumerable<ActivityEntry> entries = _filter switch
            {
                1 => _view.Activity.Where(a => a.Kind == ActivityKind.PowerCycle || a.Kind == ActivityKind.AutoPowerCycle || a.Kind == ActivityKind.PowerCycleFailed),
                2 => _view.Activity.Where(a => a.IsProblem || a.Kind == ActivityKind.NotPowerCycled),
                3 => _view.Activity.Where(a => a.Kind == ActivityKind.SwitchOffline || a.Kind == ActivityKind.SwitchOnline || a.Kind == ActivityKind.ControllerConnected || a.Kind == ActivityKind.ControllerUnreachable || a.Kind == ActivityKind.ManyOffline),
                _ => _view.Activity,
            };
            Rows = entries.Select(a => new ActivityRow(a, _now) { Columns = Columns }).ToList();
            Raise(nameof(Rows));
            Raise(nameof(IsEmpty));
        }
    }
}
