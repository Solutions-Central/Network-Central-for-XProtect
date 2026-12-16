using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using NetworkCentral.Core.Activity;
using NetworkCentral.Core.Cameras;
using NetworkCentral.Core.Network;
using NetworkCentral.Core.Protocol;
using NetworkCentral.Core.Recovery;
using NetworkCentral.Core.Text;

namespace NetworkCentral.Ui.ViewModels
{
    /// <summary>A label and its value in a details card.</summary>
    public sealed class Fact
    {
        public Fact(string label, string value)
        {
            Label = label;
            Value = value;
        }

        public string Label { get; }

        public string Value { get; }
    }

    /// <summary>One camera (XProtect hardware) in a list.</summary>
    public sealed class DeviceRow : ObservableObject
    {
        /// <summary>The column widths of the table this row is in (null outside a table).</summary>
        public ColumnLayout? Columns { get; set; }

        private bool _isSelected;

        public DeviceRow(DeviceView d, NetworkView view, DateTimeOffset now, Action<DeviceRow>? open)
        {
            Device = d;
            Name = d.Name;
            Model = d.Model;
            Where = WhereText(d);
            PortView? port = d.Port != null ? view.Switch(d.SwitchMac)?.Port(d.Port.Value) : null;
            PoeText = port?.Poe == PoeState.Delivering ? Phrases.Watts(port.PoeWatts) : string.Empty;
            string status = Phrases.Status(d);
            Pill = PillFor(status);
            Detail = Phrases.StatusDetail(d, view.Controllers.FirstOrDefault(c => c.Id == d.ControllerId), now) ?? string.Empty;
            Severity = status switch
            {
                "Recovery Failed" => 0,
                "Offline" when d.Blocked != null || !d.AutoRecovery => 1,
                "Offline" => 2,
                "Restarting" => 3,
                "Unknown" => 5,
                _ => 9,
            };
            Open = new RelayCommand(() => open?.Invoke(this));
        }

        public DeviceView Device { get; }

        public Guid Id => Device.Id;

        public string Name { get; }

        public string Model { get; }

        public string Where { get; }

        public string PoeText { get; }

        public Pill Pill { get; }

        public string Detail { get; }

        public bool HasDetail => Detail.Length > 0;

        /// <summary>Lower is more urgent.</summary>
        public int Severity { get; }

        public bool NeedsAttention => Severity < 5;

        public bool IsSelected
        {
            get => _isSelected;
            set => Set(ref _isSelected, value);
        }

        public ICommand Open { get; }

        public static string WhereText(DeviceView d)
        {
            if (d.Wireless) return "Wi-Fi";
            if (d.SwitchName != null && d.Port != null) return d.SwitchName + " · Port " + d.Port.Value.ToString(CultureInfo.InvariantCulture);
            if (d.SwitchName != null) return d.SwitchName + " · Port Unknown";
            if (d.SwitchMac != null && d.Port != null) return "Port " + d.Port.Value.ToString(CultureInfo.InvariantCulture);
            return "Not Found on the Network";
        }

        public static Pill PillFor(string status) => status switch
        {
            "Online" => Palette.Online(),
            "Offline" => Palette.Warning(status),
            "Restarting" => Palette.Working(status),
            "Recovery Failed" => Palette.Alarm(status),
            _ => Palette.Neutral(status),
        };
    }

    /// <summary>One switch in a list.</summary>
    public sealed class SwitchRow : ObservableObject
    {
        private bool _isSelected;

        public SwitchRow(SwitchView s, NetworkView view, Action<SwitchRow> open)
        {
            Fill(s, view);
            Open = new RelayCommand(() => open(this));
        }

        /// <summary>
        /// Takes newer data for the same switch. The list keeps this row, and with it the keyboard focus,
        /// instead of building a new one every time the view changes.
        /// </summary>
        public void Update(SwitchView s, NetworkView view)
        {
            Fill(s, view);
            RaiseAll();
        }

        private void Fill(SwitchView s, NetworkView view)
        {
            Switch = s;
            Name = s.Name;
            Model = s.Model;
            int cameras = s.Ports.Sum(p => p.Hardware.Count);
            int offline = s.Ports.SelectMany(p => p.Hardware).Count(h => view.Device(h)?.Health == CameraHealth.Offline);
            CamerasText = cameras == 0 ? "No Cameras" : Phrases.Plural(cameras, "Camera");
            WattsText = s.PoeWatts > 0 ? Phrases.Watts(s.PoeWatts) : string.Empty;
            IsProblem = !s.Online || offline > 0;
            StatusText = !s.Online ? s.State : offline > 0 ? Phrases.Plural(offline, "Camera") + " Offline" : "Online";
            StatusBrush = !s.Online ? Palette.AlarmText : offline > 0 ? Palette.WarnText : Palette.TextSecondary;
        }

        private bool _dropBefore;
        private bool _dropAfter;

        public SwitchView Switch { get; private set; } = null!;

        public string Mac => Switch.Mac;

        /// <summary>A dragged switch would land just above this one.</summary>
        public bool DropBefore
        {
            get => _dropBefore;
            set => Set(ref _dropBefore, value);
        }

        /// <summary>A dragged switch would land just below this one (the last).</summary>
        public bool DropAfter
        {
            get => _dropAfter;
            set => Set(ref _dropAfter, value);
        }

        public string Name { get; private set; } = string.Empty;

        public string Model { get; private set; } = string.Empty;

        public string CamerasText { get; private set; } = string.Empty;

        public string WattsText { get; private set; } = string.Empty;

        public string StatusText { get; private set; } = string.Empty;

        public Brush StatusBrush { get; private set; } = Palette.TextSecondary;

        public bool IsProblem { get; private set; }

        public bool IsSelected
        {
            get => _isSelected;
            set => Set(ref _isSelected, value);
        }

        public ICommand Open { get; }
    }

    /// <summary>One block of ports in the switch drawing, as on the hardware.</summary>
    public sealed class TileBlock
    {
        public TileBlock(int rows, int columns, IReadOnlyList<PortTile> tiles, bool low, double gapBefore)
        {
            Rows = rows;
            Columns = columns;
            Tiles = tiles;
            VerticalAlignment = low ? VerticalAlignment.Bottom : VerticalAlignment.Top;
            Margin = new Thickness(gapBefore, 0, 0, 0);
        }

        public int Rows { get; }

        public int Columns { get; }

        public IReadOnlyList<PortTile> Tiles { get; }

        public VerticalAlignment VerticalAlignment { get; }

        public Thickness Margin { get; }
    }

    /// <summary>One port in the switch drawing.</summary>
    public sealed class PortTile : ObservableObject
    {
        private bool _isSelected;

        private PortTile()
        {
            Number = string.Empty;
            Fill = Brushes.Transparent;
            Edge = Brushes.Transparent;
            NumberBrush = Brushes.Transparent;
            ToolTip = string.Empty;
            Select = new RelayCommand(() => { });
            IsBlank = true;
            Selectable = false;
        }

        public PortTile(PortView p, NetworkView view, Action<PortTile> select)
        {
            Port = p;
            Number = p.Index.ToString(CultureInfo.InvariantCulture);
            Select = new RelayCommand(() => select(this));
            if (p.Hardware.Count == 0)
            {
                // Not an XProtect port: drawn so the switch looks like the real thing, but nothing about it is shown.
                Selectable = false;
                Fill = Palette.PortQuiet;
                Edge = Palette.PortDownEdge;
                NumberBrush = Palette.PortQuietNumber;
                UplinkMark = p.IsUplink ? Visibility.Visible : Visibility.Collapsed;
                ToolTip = "Port " + Number + (p.IsUplink ? " · Uplink" : p.Downstream != null ? " · " + p.Downstream : string.Empty);
                return;
            }

            bool up = p.Link == LinkState.Up;
            var devices = p.Hardware.Select(h => view.Device(h)).Where(d => d != null).Select(d => d!).ToList();
            bool failed = devices.Any(d => Phrases.Status(d) == "Recovery Failed");
            bool offline = devices.Any(d => d.Health == CameraHealth.Offline);
            Fill = up ? Palette.PortUp : Palette.PortDown;
            NumberBrush = up ? Palette.PortUpNumber : Palette.PortDownNumber;
            Edge = failed ? Palette.PortAlarmEdge : offline ? Palette.PortWarnEdge : up ? Palette.PortUpEdge : Palette.PortDownEdge;
            EdgeThickness = new Thickness(failed || offline ? 2 : 1);
            PoeMark = p.Poe == PoeState.Delivering && !p.IsUplink ? Visibility.Visible : Visibility.Collapsed;
            UplinkMark = p.IsUplink ? Visibility.Visible : Visibility.Collapsed;
            ToolTip = "Port " + Number + " · " + string.Join(", ", devices.Select(d => d.Name)) + "\n" + (up ? Phrases.Speed(p.SpeedMbps) : "No Link") + " · " + Phrases.Poe(p);
        }

        public static PortTile Blank() => new PortTile();

        public PortView? Port { get; }

        public bool IsBlank { get; }

        public Visibility TileVisibility => IsBlank ? Visibility.Hidden : Visibility.Visible;

        public string Number { get; }

        public Brush Fill { get; }

        public Brush Edge { get; }

        public Thickness EdgeThickness { get; } = new Thickness(1);

        public Brush NumberBrush { get; }

        public Visibility PoeMark { get; } = Visibility.Collapsed;

        public Visibility UplinkMark { get; } = Visibility.Collapsed;

        public string ToolTip { get; }

        /// <summary>Only ports with an XProtect device can be picked.</summary>
        public bool Selectable { get; } = true;

        public bool IsSelected
        {
            get => _isSelected;
            set => Set(ref _isSelected, value);
        }

        public ICommand Select { get; }
    }

    /// <summary>One port in the list under the switch drawing.</summary>
    public sealed class PortRow : ObservableObject
    {
        /// <summary>The column widths of the table this row is in (null outside a table).</summary>
        public ColumnLayout? Columns { get; set; }

        private bool _isSelected;

        public PortRow(PortView p, NetworkView view, Action<PortRow> select)
        {
            Port = p;
            Number = p.Index.ToString(CultureInfo.InvariantCulture);
            var devices = p.Hardware.Select(h => view.Device(h)).Where(d => d != null).Select(d => d!).ToList();
            Device = string.Join(", ", devices.Select(d => d.Name));
            DeviceBrush = Palette.Text;
            LinkText = p.Link == LinkState.Up ? Phrases.Speed(p.SpeedMbps) : "No Link";
            PoeText = p.Poe switch
            {
                PoeState.Delivering => Phrases.Watts(p.PoeWatts) is string w && w.Length > 0 ? w : "On",
                PoeState.Idle => "On",
                PoeState.Off => "Off",
                PoeState.Limited => "Limited",
                PoeState.NotAvailable => "—",
                _ => "Unknown",
            };
            DeviceView? first = devices.OrderBy(d => d.Health == CameraHealth.Offline ? 0 : 1).FirstOrDefault();
            Pill = first != null ? DeviceRow.PillFor(Phrases.Status(first)) : null;
            Select = new RelayCommand(() => select(this));
        }

        public PortView Port { get; }

        public string Number { get; }

        public string Device { get; }

        public Brush DeviceBrush { get; }

        public string LinkText { get; }

        public string PoeText { get; }

        public Pill? Pill { get; }

        public bool HasPill => Pill != null;

        public bool IsSelected
        {
            get => _isSelected;
            set => Set(ref _isSelected, value);
        }

        public ICommand Select { get; }
    }

    /// <summary>One line of activity.</summary>
    public sealed class ActivityRow
    {
        /// <summary>The column widths of the table this row is in (null outside a table).</summary>
        public ColumnLayout? Columns { get; set; }

        public ActivityRow(ActivityEntry e, DateTimeOffset now)
        {
            Entry = e;
            When = Phrases.Ago(e.At, now);
            Title = e.Title;
            Subject = e.Subject;
            Detail = e.Detail;
            Who = !string.IsNullOrEmpty(e.User) ? e.User! : IsAutomatic(e.Kind) ? "Automatic" : string.Empty;
            TitleBrush = e.IsProblem ? Palette.AlarmText : Palette.Text;
        }

        public ActivityEntry Entry { get; }

        public string When { get; }

        public string Title { get; }

        public string Subject { get; }

        public string Detail { get; }

        public string Who { get; }

        public Brush TitleBrush { get; }

        /// <summary>Things the plugin decided on its own. Observations (a camera stopped or came back) have no actor.</summary>
        private static bool IsAutomatic(ActivityKind kind) => kind == ActivityKind.AutoPowerCycle || kind == ActivityKind.RecoveryFailed
            || kind == ActivityKind.NotPowerCycled || kind == ActivityKind.PowerCycleFailed;
    }
}
