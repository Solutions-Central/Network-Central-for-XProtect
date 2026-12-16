using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml;
using NetworkCentral.Core.Linking;
using NetworkCentral.Core.Protocol;
using NetworkCentral.Core.Recovery;
using NetworkCentral.Core.Security;
using NetworkCentral.Core.Service;
using NetworkCentral.Core.Text;
using NetworkCentral.Core.Vendors;
using NetworkCentral.Plugin.Client;
using NetworkCentral.Plugin.Vendors;
using VideoOS.Platform;

namespace NetworkCentral.Plugin.Admin
{
    /// <summary>
    /// One network controller's settings in the Management Client. The page is the same for every manufacturer:
    /// name, manufacturer, automatic recovery and per-camera choices. How to reach the controller comes from the
    /// manufacturer's <see cref="IConnectionPanel"/>. Built with standard controls so it looks like the
    /// Management Client's own pages.
    /// </summary>
    internal sealed class ControllerAdminControl : UserControl
    {
        private const string ControllerDefault = "Controller Setting";
        private const string Automatic = "Automatic";

        private readonly TextBox _name = new TextBox();
        private readonly ComboBox _vendor = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly TableLayoutPanel _panelHost = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Fill, Margin = new Padding(0) };
        private readonly List<string> _vendorIds = new List<string>();
        private IConnectionPanel? _panel;
        private string _panelVendor = string.Empty;

        private readonly CheckBox _auto = new CheckBox { Text = "Power Cycle Cameras That Stop Responding", AutoSize = true };
        private readonly NumericUpDown _delay = AdminLayout.Number(1, 60);
        private readonly NumericUpDown _wait = AdminLayout.Number(1, 30);
        private readonly NumericUpDown _attempts = AdminLayout.Number(1, 5);
        private readonly NumericUpDown _outage = AdminLayout.Number(2, 50);
        private readonly NumericUpDown _hourly = AdminLayout.Number(1, 100);

        private readonly DataGridView _grid = new DataGridView();
        private readonly Label _gridNote = AdminLayout.Note(string.Empty);

        private readonly Dictionary<string, string> _switchMacs = new Dictionary<string, string>(StringComparer.Ordinal);
        private Item? _item;
        private string? _serverKey;
        private bool _filling;
        private bool _gridLive;
        private bool _gridEdited;
        private IDisposable? _subscription;

        public ControllerAdminControl()
        {
            VendorCatalog.RegisterAll();
            AutoScroll = true;
            Font = SystemFonts.MessageBoxFont;
            BuildLayout();

            _name.TextChanged += (s, e) => Changed();
            _vendor.SelectedIndexChanged += (s, e) =>
            {
                if (_filling || _vendor.SelectedIndex < 0) return;
                ShowPanel(_vendorIds[_vendor.SelectedIndex]);
                Changed();
            };
            foreach (NumericUpDown n in new[] { _delay, _wait, _attempts, _outage, _hourly }) n.ValueChanged += (s, e) => Changed();
            _auto.CheckedChanged += (s, e) =>
            {
                foreach (NumericUpDown n in new[] { _delay, _wait, _attempts }) n.Enabled = _auto.Checked;
                Changed();
            };
            _grid.CellValueChanged += (s, e) =>
            {
                if (!_filling) _gridEdited = true;
                Changed();
            };
            _grid.CurrentCellDirtyStateChanged += (s, e) =>
            {
                if (_grid.IsCurrentCellDirty) _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };
            _grid.DataError += (s, e) => e.ThrowException = false;
        }

        /// <summary>Tells the Management Client to enable Save.</summary>
        public event EventHandler? ConfigurationChangedByUser;

        public string ItemName => _name.Text.Trim();

        public void SetItemName(string name)
        {
            _filling = true;
            _name.Text = name;
            _filling = false;
        }

        public void Fill(Item item)
        {
            _filling = true;
            try
            {
                _item = item;
                var p = item.Properties;
                _name.Text = item.Name;

                // The manufacturer list: every installed one, plus the saved one if this build does not know it.
                string saved = ControllerProperties.VendorOf(p.ToDictionary(x => x.Key, x => x.Value));
                _vendorIds.Clear();
                _vendor.Items.Clear();
                foreach (INetworkVendor v in NetworkVendors.All.OrderBy(v => v.Name, StringComparer.CurrentCultureIgnoreCase))
                {
                    _vendorIds.Add(v.Id);
                    _vendor.Items.Add(v.Name);
                }

                if (!_vendorIds.Contains(saved, StringComparer.OrdinalIgnoreCase))
                {
                    _vendorIds.Add(saved);
                    _vendor.Items.Add(saved + " (Not Supported by This Version)");
                }

                _vendor.SelectedIndex = _vendorIds.FindIndex(v => string.Equals(v, saved, StringComparison.OrdinalIgnoreCase));
                _vendor.Enabled = _vendorIds.Count > 1;
                ShowPanel(saved);

                RecoveryPolicy policy = ControllerProperties.ReadPolicy(p.ToDictionary(x => x.Key, x => x.Value));
                _auto.Checked = policy.Enabled;
                _delay.Value = (int)policy.OfflineDelay.TotalMinutes;
                _wait.Value = (int)policy.StartWait.TotalMinutes;
                _attempts.Value = policy.MaxAttempts;
                _outage.Value = policy.OutageLimit;
                _hourly.Value = policy.HourlyLimit;
                foreach (NumericUpDown n in new[] { _delay, _wait, _attempts }) n.Enabled = _auto.Checked;

                FillGrid(item, ClientLink.Instance.View);
            }
            finally
            {
                _filling = false;
            }

            // Ask the Event Server for its key now, so saving does not have to wait for it.
            _ = Task.Run(async () =>
            {
                string? key = await ClientLink.Instance.GetServerKeyAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                if (key != null) _serverKey = key;
            });
            if (_subscription == null)
            {
                ClientLink.Instance.ViewChanged += OnView;
                _subscription = ClientLink.Instance.Subscribe(fast: false);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_subscription != null)
                {
                    ClientLink.Instance.ViewChanged -= OnView;
                    _subscription.Dispose();
                    _subscription = null;
                }

                _panel?.Dispose();
                _panel = null;
            }

            base.Dispose(disposing);
        }

        /// <summary>The first answer from the Event Server fills in the camera list, unless the administrator already edited it.</summary>
        private void OnView(object? sender, NetworkView view)
        {
            if (_gridLive || _gridEdited || _item == null || IsDisposed || !IsHandleCreated) return;
            BeginInvoke(new Action(() =>
            {
                if (_gridLive || _gridEdited || _item == null) return;
                _filling = true;
                try
                {
                    FillGrid(_item, view);
                }
                finally
                {
                    _filling = false;
                }
            }));
        }

        public void Clear()
        {
            _item = null;
            _panel?.Clear();
        }

        public bool TrySave(Item item, out string error)
        {
            error = string.Empty;
            var p = item.Properties;
            string name = _name.Text.Trim();
            if (name.Length == 0)
            {
                error = "Enter a name for the network controller.";
                return false;
            }

            if (_panel == null)
            {
                error = "This version of Network Central cannot edit this manufacturer's settings. Update Network Central on this computer.";
                return false;
            }

            if (!TryReadGrid(out Dictionary<Guid, DeviceSettings> devices, out error)) return false;

            // A controller that changes manufacturer starts its connection settings from scratch.
            string savedVendor = ControllerProperties.VendorOf(p.ToDictionary(x => x.Key, x => x.Value));
            if (!string.Equals(savedVendor, _panelVendor, StringComparison.OrdinalIgnoreCase))
            {
                foreach (string key in p.Keys.Where(k => !ControllerProperties.IsCommon(k)).ToList()) p.Remove(key);
            }

            if (!_panel.TrySave(p, Encrypt, out error)) return false;

            item.Name = name;
            p[ControllerSettings.Vendor] = _panelVendor;
            ControllerProperties.WritePolicy(p, new RecoveryPolicy
            {
                Enabled = _auto.Checked,
                OfflineDelay = TimeSpan.FromMinutes((double)_delay.Value),
                StartWait = TimeSpan.FromMinutes((double)_wait.Value),
                MaxAttempts = (int)_attempts.Value,
                OutageLimit = (int)_outage.Value,
                HourlyLimit = (int)_hourly.Value,
            });
            p[ControllerProperties.Devices] = ControllerProperties.WriteDevices(devices);
            return true;
        }

        /// <summary>Encrypts a secret so only the Event Server can read it; null when its key cannot be had.</summary>
        private string? Encrypt(string secret) => ServerKey() is string key ? SecretBox.Encrypt(secret, key) : null;

        private void ShowPanel(string vendorId)
        {
            if (_panel != null && string.Equals(_panelVendor, vendorId, StringComparison.OrdinalIgnoreCase))
            {
                if (_item != null) _panel.Fill(_item);
                return;
            }

            _panel?.Dispose();
            _panelHost.Controls.Clear();
            _panelVendor = vendorId;
            _panel = VendorCatalog.CreatePanel(vendorId, new ConnectionContext(ServerReport));
            if (_panel == null)
            {
                _panelHost.Controls.Add(AdminLayout.Note("This version of Network Central has no settings page for this manufacturer."));
                return;
            }

            _panel.Changed += (s, e) => Changed();
            _panelHost.Controls.Add(_panel.View);
            if (_item != null) _panel.Fill(_item);
        }

        private ControllerView? ServerReport()
        {
            Guid? id = _item?.FQID?.ObjectId;
            return id == null ? null : ClientLink.Instance.View?.Controllers.FirstOrDefault(c => c.Id == id.Value);
        }

        private string? ServerKey()
        {
            if (_serverKey != null) return _serverKey;
            try
            {
                _serverKey = Task.Run(() => ClientLink.Instance.GetServerKeyAsync(TimeSpan.FromSeconds(6))).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(ServerKey), ex);
            }

            if (_serverKey != null) return _serverKey;

            // The Event Server also publishes its key in the configuration when it starts.
            try
            {
                XmlNode? node = Configuration.Instance.GetOptionsConfiguration(Ids.KeyOptions, false);
                string? published = node?.InnerText;
                if (!string.IsNullOrWhiteSpace(published)) _serverKey = published;
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(ServerKey), ex);
            }

            return _serverKey;
        }

        private void FillGrid(Item item, NetworkView? view)
        {
            _grid.Rows.Clear();
            _switchMacs.Clear();
            Guid consoleId = item.FQID?.ObjectId ?? Guid.Empty;
            Dictionary<Guid, DeviceSettings> saved = ControllerProperties.ReadDevices(Get(item.Properties, ControllerProperties.Devices));

            var switchChoices = new List<string> { Automatic };
            if (view != null)
            {
                // Every switch on the controller, so a camera it cannot place can be put on any of them.
                foreach (SwitchRef s in view.AllSwitches.Where(s => s.ControllerId == consoleId))
                {
                    string label = view.AllSwitches.Count(x => x.Name == s.Name) > 1 ? s.Name + " (" + s.Mac.ToUpperInvariant() + ")" : s.Name;
                    _switchMacs[label] = s.Mac;
                    switchChoices.Add(label);
                }
            }

            var switchColumn = (DataGridViewComboBoxColumn)_grid.Columns["Switch"];
            switchColumn.Items.Clear();
            switchColumn.Items.AddRange(switchChoices.Cast<object>().ToArray());

            IEnumerable<DeviceView> devices = view?.Devices.Where(d => d.ControllerId == consoleId || d.ControllerId == null || saved.ContainsKey(d.Id)) ?? Enumerable.Empty<DeviceView>();
            foreach (DeviceView d in devices)
            {
                saved.TryGetValue(d.Id, out DeviceSettings? s);
                string switchLabel = Automatic;
                if (s?.Port != null)
                {
                    switchLabel = _switchMacs.FirstOrDefault(x => x.Value == s.Port.SwitchMac).Key ?? AddUnknownSwitch(switchColumn, s.Port.SwitchMac);
                }

                int row = _grid.Rows.Add(d.Name, Where(d), Phrases.Found(d.LinkSource), ModeText(s?.Mode ?? RecoveryMode.Default), switchLabel,
                    s?.Port != null ? s.Port.Port.ToString(CultureInfo.InvariantCulture) : string.Empty);
                _grid.Rows[row].Tag = d.Id;
                saved.Remove(d.Id);
            }

            // Saved choices for hardware the Event Server has not reported (yet).
            foreach (var pair in saved)
            {
                string switchLabel = pair.Value.Port != null ? _switchMacs.FirstOrDefault(x => x.Value == pair.Value.Port.SwitchMac).Key ?? AddUnknownSwitch(switchColumn, pair.Value.Port.SwitchMac) : Automatic;
                int row = _grid.Rows.Add("Hardware " + pair.Key.ToString().Substring(0, 8), "Not Reported", string.Empty, ModeText(pair.Value.Mode), switchLabel,
                    pair.Value.Port?.Port.ToString(CultureInfo.InvariantCulture) ?? string.Empty);
                _grid.Rows[row].Tag = pair.Key;
            }

            _gridLive = view != null;
            _gridEdited = false;
            _gridNote.Text = view == null
                ? "The Event Server has not answered yet, so cameras and switches are not listed. Choices saved earlier are kept."
                : "Leave Set Port On at Automatic unless a camera sits where the controller cannot see it, for example behind a PoE injector on a managed port.";
        }

        private string AddUnknownSwitch(DataGridViewComboBoxColumn column, string mac)
        {
            string label = mac.ToUpperInvariant();
            if (!_switchMacs.ContainsKey(label))
            {
                _switchMacs[label] = mac;
                column.Items.Add(label);
            }

            return label;
        }

        private bool TryReadGrid(out Dictionary<Guid, DeviceSettings> devices, out string error)
        {
            devices = new Dictionary<Guid, DeviceSettings>();
            error = string.Empty;
            foreach (DataGridViewRow row in _grid.Rows)
            {
                if (!(row.Tag is Guid id)) continue;
                RecoveryMode mode = ModeFrom(row.Cells["Mode"].Value as string);
                string switchLabel = row.Cells["Switch"].Value as string ?? Automatic;
                string portText = (row.Cells["Port"].Value as string ?? string.Empty).Trim();
                ManualPort? port = null;
                if (switchLabel != Automatic)
                {
                    if (!int.TryParse(portText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) || n < 1 || n > 128)
                    {
                        error = "Enter a port number for " + row.Cells["Camera"].Value + ", or set its switch back to Automatic.";
                        return false;
                    }

                    port = new ManualPort(_switchMacs.TryGetValue(switchLabel, out string? mac) ? mac : switchLabel, n);
                }

                if (mode != RecoveryMode.Default || port != null) devices[id] = new DeviceSettings(mode, port);
            }

            return true;
        }

        private void Changed()
        {
            if (!_filling) ConfigurationChangedByUser?.Invoke(this, EventArgs.Empty);
        }

        private void BuildLayout()
        {
            var page = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Padding = new Padding(12) };

            var connection = AdminLayout.Group("Network Controller");
            var connectionStack = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1 };
            var common = AdminLayout.Form();
            AdminLayout.Row(common, "Name", _name);
            AdminLayout.Row(common, "Manufacturer", _vendor);
            connectionStack.Controls.Add(common);
            connectionStack.Controls.Add(_panelHost);
            connection.Controls.Add(connectionStack);
            page.Controls.Add(connection);

            var recovery = AdminLayout.Group("Automatic Recovery");
            var r = AdminLayout.Form();
            recovery.Controls.Add(r);
            AdminLayout.Row(r, string.Empty, _auto, AdminLayout.Note("When a camera stops responding to XProtect, its PoE port is turned off and on again. Cameras behind uplinks, on shared ports or on switches that are down are never power cycled."));
            AdminLayout.Row(r, "Wait Before Power Cycling", AdminLayout.WithUnit(_delay, "minutes offline"));
            AdminLayout.Row(r, "Time to Start", AdminLayout.WithUnit(_wait, "minutes before trying again"));
            AdminLayout.Row(r, "Attempts", AdminLayout.WithUnit(_attempts, "power cycles, then report Camera Recovery Failed"));
            AdminLayout.Row(r, "Switch Outage", AdminLayout.WithUnit(_outage, "cameras going offline together on one switch means the switch itself is the problem"));
            AdminLayout.Row(r, "Hourly Limit", AdminLayout.WithUnit(_hourly, "automatic power cycles per hour at most"));
            page.Controls.Add(recovery);

            var cameras = AdminLayout.Group("Cameras");
            var camerasLayout = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1 };
            BuildGrid();
            camerasLayout.Controls.Add(_grid);
            camerasLayout.Controls.Add(_gridNote);
            cameras.Controls.Add(camerasLayout);
            page.Controls.Add(cameras);

            Controls.Add(page);
        }

        private void BuildGrid()
        {
            _grid.AllowUserToAddRows = false;
            _grid.AllowUserToDeleteRows = false;
            _grid.AllowUserToResizeRows = false;
            _grid.RowHeadersVisible = false;
            _grid.SelectionMode = DataGridViewSelectionMode.CellSelect;
            _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            _grid.BackgroundColor = SystemColors.Window;
            _grid.Width = 860;
            _grid.Height = 320;
            _grid.Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right;
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Camera", HeaderText = "Camera", ReadOnly = true, FillWeight = 26 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Where", HeaderText = "Connected To", ReadOnly = true, FillWeight = 26 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Found", HeaderText = "Found By", ReadOnly = true, FillWeight = 14 });
            var mode = new DataGridViewComboBoxColumn { Name = "Mode", HeaderText = "Auto Recovery", FillWeight = 14, FlatStyle = FlatStyle.Flat };
            mode.Items.AddRange(ControllerDefault, "On", "Off");
            _grid.Columns.Add(mode);
            _grid.Columns.Add(new DataGridViewComboBoxColumn { Name = "Switch", HeaderText = "Set Port On", FillWeight = 16, FlatStyle = FlatStyle.Flat });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Port", HeaderText = "Port", FillWeight = 6 });
        }

        private static string Get(IDictionary<string, string> p, string key) => p.TryGetValue(key, out string? v) && v != null ? v : string.Empty;

        private static string Where(DeviceView d)
        {
            if (d.Wireless) return "Wi-Fi";
            if (d.SwitchName != null && d.Port != null) return d.SwitchName + ", Port " + d.Port.Value.ToString(CultureInfo.InvariantCulture);
            if (d.SwitchName != null) return d.SwitchName + ", Port Unknown";
            return "Not Found on the Network";
        }

        private static string ModeText(RecoveryMode mode) => mode == RecoveryMode.On ? "On" : mode == RecoveryMode.Off ? "Off" : ControllerDefault;

        private static RecoveryMode ModeFrom(string? text) => text == "On" ? RecoveryMode.On : text == "Off" ? RecoveryMode.Off : RecoveryMode.Default;
    }
}
