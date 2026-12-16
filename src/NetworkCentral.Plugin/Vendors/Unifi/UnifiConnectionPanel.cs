using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using NetworkCentral.Core.Network;
using NetworkCentral.Core.Protocol;
using NetworkCentral.Core.Security;
using NetworkCentral.Core.Text;
using NetworkCentral.Core.Transport;
using NetworkCentral.Core.Vendors;
using NetworkCentral.Plugin.Admin;
using NetworkCentral.Vendors.Unifi;
using VideoOS.Platform;

namespace NetworkCentral.Plugin.Vendors.Unifi
{
    /// <summary>
    /// UniFi's connection settings in the Management Client: address, API key, site, an optional local account,
    /// a connection test, and trusting the console's self-signed certificate by its fingerprint.
    /// </summary>
    internal sealed class UnifiConnectionPanel : IConnectionPanel
    {
        private readonly ConnectionContext _context;
        private readonly TableLayoutPanel _view = AdminLayout.Form();
        private readonly TextBox _address = new TextBox();
        private readonly ComboBox _site = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown };
        private readonly TextBox _apiKey = new TextBox { UseSystemPasswordChar = true };
        private readonly Label _apiKeyNote = AdminLayout.Note(string.Empty);
        private readonly TextBox _user = new TextBox();
        private readonly TextBox _password = new TextBox { UseSystemPasswordChar = true };
        private readonly Label _passwordNote = AdminLayout.Note(string.Empty);
        private readonly Button _test = new Button { Text = "Test Connection", AutoSize = true };
        private readonly Label _testResult = new Label { AutoSize = true, MaximumSize = new Size(560, 0), Padding = new Padding(0, 6, 0, 0) };
        private readonly CheckBox _trust = new CheckBox { AutoSize = true, Visible = false };

        private Item? _item;
        private string? _offeredCertificate;
        private bool _filling;
        private CancellationTokenSource? _testCancel;

        public UnifiConnectionPanel(ConnectionContext context)
        {
            _context = context;
            AdminLayout.Row(_view, "Address", _address, AdminLayout.Note("Host name or IP address of the console, for example 192.168.1.1. Add :8443 for a self-hosted UniFi Network Application."));
            AdminLayout.Row(_view, "API Key", _apiKey, _apiKeyNote);
            AdminLayout.Row(_view, "Site", _site, AdminLayout.Note("Leave empty for the console's only or default site."));
            AdminLayout.Row(_view, "Local User Name", _user);
            AdminLayout.Row(_view, "Local Password", _password, _passwordNote);
            var testRow = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0, 6, 0, 0) };
            testRow.Controls.Add(_test);
            testRow.Controls.Add(_testResult);
            testRow.Controls.Add(_trust);
            AdminLayout.Row(_view, string.Empty, testRow);

            foreach (Control c in new Control[] { _address, _site, _apiKey, _user, _password }) c.TextChanged += (s, e) => OnChanged();
            _trust.CheckedChanged += (s, e) => OnChanged();
            _test.Click += async (s, e) => await TestAsync();
        }

        public event EventHandler? Changed;

        public Control View => _view;

        public void Fill(Item item)
        {
            _filling = true;
            try
            {
                _item = item;
                var p = item.Properties;
                _address.Text = Get(p, UnifiVendor.Address);
                _site.Items.Clear();
                _site.Text = Get(p, UnifiVendor.Site);
                _apiKey.Text = string.Empty;
                _apiKeyNote.Text = SecretBox.IsEncrypted(Get(p, UnifiVendor.ApiKey))
                    ? "A key is saved. Only the Event Server can read it. Type a new key to replace it."
                    : "Create a key in UniFi Network under Settings, Control Plane, Integrations.";
                _user.Text = Get(p, UnifiVendor.Username);
                _password.Text = string.Empty;
                _passwordNote.Text = SecretBox.IsEncrypted(Get(p, UnifiVendor.Password))
                    ? "A password is saved. Type a new one to replace it."
                    : "Optional. Some UniFi versions only share which port each camera is on with a local account. A View Only role is enough.";
                string cert = Get(p, UnifiVendor.Certificate);
                _offeredCertificate = cert.Length > 0 ? cert : null;
                _trust.Visible = cert.Length > 0;
                _trust.Checked = cert.Length > 0;
                _trust.Text = cert.Length > 0 ? "Trust the console's certificate " + Short(cert) : string.Empty;
                _testResult.Text = string.Empty;
            }
            finally
            {
                _filling = false;
            }
        }

        public bool TrySave(IDictionary<string, string> p, Func<string, string?> encrypt, out string error)
        {
            error = string.Empty;
            string address = _address.Text.Trim();
            if (address.Length == 0)
            {
                error = "Enter the address of the UniFi console, for example 192.168.1.1.";
                return false;
            }

            string apiKey = _apiKey.Text.Trim();
            string user = _user.Text.Trim();
            string password = _password.Text;
            if (apiKey.Length == 0 && !SecretBox.IsEncrypted(Get(p, UnifiVendor.ApiKey)) && user.Length == 0)
            {
                error = "Enter an API key. Create one in UniFi Network under Settings, Control Plane, Integrations.";
                return false;
            }

            if (user.Length > 0 && password.Length == 0 && !SecretBox.IsEncrypted(Get(p, UnifiVendor.Password)))
            {
                error = "Enter the password for the local UniFi account, or clear the user name.";
                return false;
            }

            string? sealedKey = null;
            string? sealedPassword = null;
            if (apiKey.Length > 0 || password.Length > 0)
            {
                sealedKey = apiKey.Length > 0 ? encrypt(apiKey) : null;
                sealedPassword = password.Length > 0 ? encrypt(password) : null;
                if ((apiKey.Length > 0 && sealedKey == null) || (password.Length > 0 && sealedPassword == null))
                {
                    error = "The Event Server did not answer, so the API key and password cannot be saved securely. "
                        + "Check that Network Central is installed on the Event Server and that the Event Server is running, then save again.";
                    return false;
                }
            }

            if (sealedKey != null) p[UnifiVendor.ApiKey] = sealedKey;
            if (sealedPassword != null) p[UnifiVendor.Password] = sealedPassword;
            p[UnifiVendor.Address] = address;
            p[UnifiVendor.Site] = _site.Text.Trim();
            p[UnifiVendor.Username] = user;
            if (user.Length == 0) p.Remove(UnifiVendor.Password);
            if (_trust.Checked && _offeredCertificate != null) p[UnifiVendor.Certificate] = _offeredCertificate;
            else p.Remove(UnifiVendor.Certificate);

            _apiKey.Text = string.Empty;
            _password.Text = string.Empty;
            return true;
        }

        public void Clear()
        {
            _item = null;
            _testCancel?.Cancel();
        }

        public void Dispose()
        {
            _testCancel?.Cancel();
            _view.Dispose();
        }

        private void OnChanged()
        {
            if (!_filling) Changed?.Invoke(this, EventArgs.Empty);
        }

        private async Task TestAsync()
        {
            _testCancel?.Cancel();
            var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            _testCancel = cancel;
            _test.Enabled = false;
            _testResult.ForeColor = SystemColors.ControlText;
            _testResult.Text = "Connecting…";

            try
            {
                string apiKey = _apiKey.Text.Trim();
                bool keySavedOnly = apiKey.Length == 0 && _item != null && SecretBox.IsEncrypted(Get(_item.Properties, UnifiVendor.ApiKey));
                if (keySavedOnly && _password.Text.Length == 0)
                {
                    // Only the Event Server can read the saved key; report what it sees instead.
                    ShowServerStatus();
                    return;
                }

                var options = new UnifiOptions
                {
                    Address = _address.Text.Trim(),
                    ApiKey = apiKey.Length > 0 ? apiKey : null,
                    Username = _user.Text.Trim(),
                    Password = _password.Text,
                    Site = _site.Text.Trim(),
                    TrustedCertificate = _trust.Checked ? _offeredCertificate : null,
                };

                using var client = new UnifiClient(options);
                NetworkSnapshot snapshot = await Task.Run(() => client.ReadAsync(cancel.Token)).ConfigureAwait(true);
                IReadOnlyList<UnifiSite> sites = await Task.Run(() => client.GetSitesAsync(cancel.Token)).ConfigureAwait(true);

                string current = _site.Text;
                _site.Items.Clear();
                foreach (UnifiSite s in sites) _site.Items.Add(s.Name);
                _site.Text = string.IsNullOrEmpty(current) && sites.Count > 1 ? client.Site?.Name ?? string.Empty : current;

                int switches = snapshot.Devices.Count(d => d.Role == DeviceRole.Switch);
                int wired = snapshot.Clients.Count(c => c.Wired);
                string platform = client.Platform == UnifiPlatform.UnifiOs ? "UniFi OS console" : "UniFi Network Application";
                string detail = snapshot.HasPortDetail
                    ? "Camera ports are found automatically (read with the " + (client.PortDetailSource == "API Key" ? "API key" : "local account") + ")."
                    : snapshot.PortDetailProblem ?? "Camera ports cannot be read automatically.";
                _testResult.ForeColor = AdminLayout.Good;
                _testResult.Text = "Connected to UniFi Network " + (client.ApplicationVersion ?? string.Empty) + " on a " + platform + ". Site "
                    + (client.Site?.Name ?? "?") + ": " + Phrases.Plural(switches, "switch").Replace("switchs", "switches") + ", "
                    + Phrases.Plural(wired, "wired client") + ". " + detail;
                if (client.LastCertificate != null && !client.LastCertificate.TrustedByWindows)
                {
                    OfferCertificate(client.LastCertificate, alreadyTrusted: true);
                }
            }
            catch (UnifiException ex)
            {
                _testResult.ForeColor = AdminLayout.Bad;
                _testResult.Text = ex.Message;
                if (ex.Kind == UnifiErrorKind.Certificate && ex.Certificate != null)
                {
                    OfferCertificate(ex.Certificate, alreadyTrusted: false);
                    _testResult.Text = "The console uses a certificate Windows does not trust, which is normal for UniFi consoles. "
                        + "Compare the fingerprint below with the one your browser shows for https://" + _address.Text.Trim() + ", tick the box, and test again.";
                }
            }
            catch (OperationCanceledException)
            {
                _testResult.Text = "Stopped.";
            }
            catch (Exception ex)
            {
                _testResult.ForeColor = AdminLayout.Bad;
                _testResult.Text = "Unexpected error: " + ex.Message;
                PluginLog.Error(nameof(TestAsync), ex);
            }
            finally
            {
                _test.Enabled = true;
            }
        }

        private void ShowServerStatus()
        {
            ControllerView? controller = _context.ServerReport();
            if (controller == null)
            {
                _testResult.Text = "The saved API key can only be read by the Event Server, and it has not reported on this console yet. "
                    + "Save first, wait a few seconds, then test again. To test from here, type the key again.";
                return;
            }

            bool ok = controller.Status == ControllerStatus.Connected;
            _testResult.ForeColor = ok ? AdminLayout.Good : AdminLayout.Bad;
            _testResult.Text = ok
                ? "The Event Server is connected to UniFi Network " + (controller.Version ?? string.Empty) + ", site " + (controller.SiteName ?? "?") + ". "
                    + (controller.HasPortDetail ? "Camera ports are found automatically." : controller.PortDetailProblem ?? string.Empty)
                : "The Event Server reports: " + (controller.Problem ?? "not connected yet.");
        }

        private void OfferCertificate(CertificateInfo cert, bool alreadyTrusted)
        {
            _offeredCertificate = cert.Sha256;
            _trust.Text = "Trust this certificate. SHA-256 fingerprint: " + cert.Display;
            _trust.Visible = true;
            if (alreadyTrusted) _trust.Checked = true;
        }

        private static string Get(IDictionary<string, string> p, string key) => p.TryGetValue(key, out string? v) && v != null ? v : string.Empty;

        private static string Short(string sha) => sha.Length > 16 ? sha.Substring(0, 16).ToUpperInvariant() + "…" : sha.ToUpperInvariant();
    }
}
