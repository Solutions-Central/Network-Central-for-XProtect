using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NetworkCentral.Core.Network;
using NetworkCentral.Core.Text;
using NetworkCentral.Core.Transport;

namespace NetworkCentral.Vendors.Unifi
{
    /// <summary>
    /// Talks to one UniFi site.
    ///
    /// The API key is used with the official UniFi Network API (Integration API) for devices, port link
    /// and PoE state, and power cycling. That API does not say which port a client is on or how many watts
    /// a port draws, so the client also reads the console's older API: first with the same API key (newer
    /// UniFi versions accept it), then with the optional local account. Without either, everything still
    /// works except automatic camera-to-port matching, which the administrator can then set by hand.
    ///
    /// Self-signed certificates are refused unless the administrator trusted that exact certificate.
    /// </summary>
    public sealed class UnifiClient : INetworkSource
    {
        private const int PageSize = 200;
        private static readonly TimeSpan LegacyRetry = TimeSpan.FromMinutes(10);
        private static readonly TimeSpan SignInRetry = TimeSpan.FromMinutes(5);

        private readonly UnifiOptions _options;
        private readonly HttpClient _http;
        private readonly Func<DateTimeOffset> _clock;
        private readonly SemaphoreSlim _connectLock = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim _signInLock = new SemaphoreSlim(1, 1);
        private readonly Dictionary<string, string> _cookies = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly object _cookieLock = new object();

        private Uri _root;
        private string _prefix = string.Empty;
        private bool _connected;
        private bool _integration;
        private UnifiSite? _site;

        private bool _legacyKeyRejected;
        private bool _sessionValid;
        private string? _csrf;
        private DateTimeOffset _legacyRetryAfter = DateTimeOffset.MinValue;
        private DateTimeOffset _signInRetryAfter = DateTimeOffset.MinValue;
        private string? _signInError;
        private readonly CertificatePin _pin;
        private DateTimeOffset _connectRetryAfter = DateTimeOffset.MinValue;
        private UnifiException? _connectError;

        /// <summary>After a refusal (wrong key, untrusted certificate), wait this long before asking the console again.</summary>
        private static readonly TimeSpan RefusedRetry = TimeSpan.FromMinutes(2);

        public UnifiClient(UnifiOptions options, HttpMessageHandler? handler = null, Func<DateTimeOffset>? clock = null)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _pin = new CertificatePin(options.TrustedCertificate);
            _clock = clock ?? (() => DateTimeOffset.UtcNow);
            _root = BuildRoot(options.Address, null);
            if (handler == null)
            {
                handler = _pin.CreateHandler();
            }

            _http = new HttpClient(handler, disposeHandler: true) { Timeout = options.Timeout };
        }

        public UnifiPlatform Platform { get; private set; }

        public string? ApplicationVersion { get; private set; }

        public UnifiSite? Site => _site;

        /// <summary>The certificate the console presented on the last new connection.</summary>
        public CertificateInfo? LastCertificate => _pin.LastCertificate;

        /// <summary>Why the reading has no port detail, written for an administrator. Null when it has it.</summary>
        public string? PortDetailProblem { get; private set; }

        /// <summary>How port detail was read: "API Key", "Local Account" or null.</summary>
        public string? PortDetailSource { get; private set; }

        public async Task ConnectAsync(CancellationToken cancellationToken)
        {
            await _connectLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_connected) return;
                if (_connectError != null && _clock() < _connectRetryAfter) throw _connectError;
                try
                {
                    if (_options.HasApiKey)
                    {
                        await FindIntegrationApiAsync(cancellationToken).ConfigureAwait(false);
                    }
                    else if (_options.HasAccount)
                    {
                        await FindWithAccountAsync(cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        throw new UnifiException(UnifiErrorKind.SignIn, "Enter an API key from UniFi Network (Settings, Control Plane, Integrations).");
                    }

                    _site = await ResolveSiteAsync(cancellationToken).ConfigureAwait(false);
                    _connected = true;
                    _connectError = null;
                }
                catch (UnifiException ex) when (ex.Kind == UnifiErrorKind.SignIn || ex.Kind == UnifiErrorKind.Certificate || ex.Kind == UnifiErrorKind.Unsupported
                    || ex.Kind == UnifiErrorKind.NotFound || ex.Kind == UnifiErrorKind.RateLimited)
                {
                    // Asking again every poll would not change the answer and could get the address blocked.
                    _connectError = ex;
                    _connectRetryAfter = _clock() + RefusedRetry;
                    throw;
                }
            }
            finally
            {
                _connectLock.Release();
            }
        }

        /// <summary>All sites on the console, for the site picker.</summary>
        public async Task<IReadOnlyList<UnifiSite>> GetSitesAsync(CancellationToken cancellationToken)
        {
            if (!_connected) await ConnectAsync(cancellationToken).ConfigureAwait(false);
            return await ReadSitesAsync(cancellationToken).ConfigureAwait(false);
        }

        public async Task<NetworkSnapshot> ReadAsync(CancellationToken cancellationToken)
        {
            if (!_connected) await ConnectAsync(cancellationToken).ConfigureAwait(false);
            UnifiSite site = _site!;

            var devices = new List<NetworkDevice>();
            var clients = new List<NetworkClient>();
            var uplinkIds = new Dictionary<string, string>();

            if (_integration)
            {
                string basePath = _prefix + "integration/v1/sites/" + Uri.EscapeDataString(site.Id) + "/";
                List<Json> overviews = await GetPagedAsync(basePath + "devices", cancellationToken).ConfigureAwait(false);

                // Port detail needs one request per device; read a few at a time.
                var parsed = new NetworkDevice[overviews.Count];
                var throttle = new SemaphoreSlim(4);
                await Task.WhenAll(overviews.Select(async (o, i) =>
                {
                    await throttle.WaitAsync(cancellationToken).ConfigureAwait(false);
                    try
                    {
                        Json details = Json.Missing;
                        string? id = o["id"].Text;
                        if (id != null && HasPorts(o))
                        {
                            details = await SendAsync(HttpMethod.Get, basePath + "devices/" + Uri.EscapeDataString(id), null, Auth.Key, cancellationToken).ConfigureAwait(false);
                            if (UnifiParser.IntegrationUplinkId(details) is string up)
                            {
                                lock (uplinkIds) uplinkIds[id] = up;
                            }
                        }

                        parsed[i] = UnifiParser.ParseIntegrationDevice(o, details);
                    }
                    finally
                    {
                        throttle.Release();
                    }
                })).ConfigureAwait(false);
                devices.AddRange(parsed);

                foreach (Json c in await GetPagedAsync(basePath + "clients", cancellationToken).ConfigureAwait(false))
                {
                    clients.Add(UnifiParser.ParseIntegrationClient(c));
                }
            }

            (List<NetworkDevice> Devices, List<NetworkClient> Clients)? legacy = await TryReadLegacyAsync(cancellationToken).ConfigureAwait(false);

            if (_integration)
            {
                var byMac = legacy?.Devices.Where(d => d.Mac.Length > 0).GroupBy(d => d.Mac).ToDictionary(g => g.Key, g => g.First());
                devices = devices.Select(d =>
                {
                    NetworkDevice merged = UnifiParser.Merge(d, byMac != null && byMac.TryGetValue(d.Mac, out var l) ? l : null);
                    if (merged.UplinkDeviceMac == null && uplinkIds.TryGetValue(d.Id, out string? upId))
                    {
                        merged = merged with { UplinkDeviceMac = devices.FirstOrDefault(x => x.Id == upId)?.Mac };
                    }

                    return merged;
                }).ToList();
            }
            else if (legacy != null)
            {
                devices = legacy.Value.Devices;
            }

            IReadOnlyList<NetworkDevice> finalDevices = UnifiParser.MarkDownstreamPorts(devices, legacy?.Devices);
            List<NetworkClient> finalClients = MergeClients(clients, legacy?.Clients, finalDevices);

            return new NetworkSnapshot
            {
                TakenAt = _clock(),
                ApplicationVersion = ApplicationVersion,
                SiteName = site.Name,
                Devices = finalDevices,
                Clients = finalClients,
                HasPortDetail = legacy != null,
                PortDetailProblem = legacy != null ? null : PortDetailProblem,
            };
        }

        public async Task PowerCycleAsync(NetworkDevice device, int port, CancellationToken cancellationToken)
        {
            if (!_connected) await ConnectAsync(cancellationToken).ConfigureAwait(false);
            UnifiSite site = _site!;

            bool hasIntegrationId = _integration && Guid.TryParse(device.Id, out _);
            if (hasIntegrationId)
            {
                string path = _prefix + "integration/v1/sites/" + Uri.EscapeDataString(site.Id) + "/devices/" + Uri.EscapeDataString(device.Id)
                    + "/interfaces/ports/" + port.ToString(CultureInfo.InvariantCulture) + "/actions";
                try
                {
                    await SendAsync(HttpMethod.Post, path, Json.Obj().Set("action", "POWER_CYCLE"), Auth.Key, cancellationToken).ConfigureAwait(false);
                    return;
                }
                catch (UnifiException ex) when (ex.Kind == UnifiErrorKind.NotFound && (_options.HasAccount || !_legacyKeyRejected))
                {
                    // Older UniFi Network versions have the Integration API but not port actions; use the older API.
                }
            }

            Json body = Json.Obj().Set("cmd", "power-cycle").Set("mac", device.Mac).Set("port_idx", port);
            await SendLegacyAsync(HttpMethod.Post, "cmd/devmgr", body, cancellationToken).ConfigureAwait(false);
        }

        public void Dispose()
        {
            _http.Dispose();
            _connectLock.Dispose();
            _signInLock.Dispose();
        }

        internal static Uri BuildRoot(string address, int? port)
        {
            string a = (address ?? string.Empty).Trim();
            if (a.Length == 0) throw new UnifiException(UnifiErrorKind.Unreachable, "Enter the address of the UniFi console.");
            if (!a.Contains("://")) a = "https://" + a;
            if (!Uri.TryCreate(a, UriKind.Absolute, out Uri? uri) || string.IsNullOrEmpty(uri.Host))
            {
                throw new UnifiException(UnifiErrorKind.Unreachable, "\"" + address + "\" is not a valid address.");
            }

            var b = new UriBuilder("https", uri.Host, port ?? (uri.IsDefaultPort || uri.Scheme == "http" ? 443 : uri.Port), "/");
            return b.Uri;
        }

        private static bool HasExplicitPort(string address)
        {
            string a = address.Trim();
            if (!a.Contains("://")) a = "https://" + a;
            return Uri.TryCreate(a, UriKind.Absolute, out Uri? uri) && !uri.IsDefaultPort;
        }

        private static bool HasPorts(Json overview)
        {
            Json i = overview["interfaces"];
            if (i.Kind == JsonKind.Array) return i.Items.Any(x => x.Text == "ports");
            return i["ports"].Exists;
        }

        private IEnumerable<(Uri Root, string Prefix)> Candidates()
        {
            // UniFi OS consoles serve the Network application under /proxy/network on 443; the self-hosted
            // Network Application serves it at the root, normally on 8443.
            if (HasExplicitPort(_options.Address))
            {
                Uri r = BuildRoot(_options.Address, null);
                yield return (r, r.Port == 8443 ? string.Empty : "proxy/network/");
                yield return (r, r.Port == 8443 ? "proxy/network/" : string.Empty);
            }
            else
            {
                Uri r443 = BuildRoot(_options.Address, 443);
                yield return (r443, "proxy/network/");
                yield return (BuildRoot(_options.Address, 8443), string.Empty);
                yield return (r443, string.Empty);
            }
        }

        private async Task FindIntegrationApiAsync(CancellationToken ct)
        {
            UnifiException? last = null;
            foreach (var (root, prefix) in Candidates())
            {
                _root = root;
                try
                {
                    Json info = await SendAsync(HttpMethod.Get, prefix + "integration/v1/info", null, Auth.Key, ct).ConfigureAwait(false);
                    _prefix = prefix;
                    _integration = true;
                    Platform = prefix.Length > 0 ? UnifiPlatform.UnifiOs : UnifiPlatform.NetworkApplication;
                    ApplicationVersion = info["applicationVersion"].Text;
                    return;
                }
                catch (UnifiException ex) when (ex.Kind == UnifiErrorKind.NotFound || ex.Kind == UnifiErrorKind.Unreachable || ex.Kind == UnifiErrorKind.Protocol)
                {
                    last ??= ex;
                    if (ex.Kind != UnifiErrorKind.Unreachable) last = ex;
                }
            }

            if (last?.Kind == UnifiErrorKind.Unreachable) throw last;
            if (_options.HasAccount)
            {
                // A Network version without the Integration API: carry on with the local account alone.
                await FindWithAccountAsync(ct).ConfigureAwait(false);
                return;
            }

            throw new UnifiException(UnifiErrorKind.Unsupported,
                "This console does not offer the UniFi Network API. Update UniFi Network to version 9.0 or later, or enter a local account instead of an API key.");
        }

        private async Task FindWithAccountAsync(CancellationToken ct)
        {
            UnifiException? last = null;
            foreach (var (root, prefix) in Candidates())
            {
                _root = root;
                Platform = prefix.Length > 0 ? UnifiPlatform.UnifiOs : UnifiPlatform.NetworkApplication;
                _sessionValid = false;
                try
                {
                    await EnsureSessionAsync(ct).ConfigureAwait(false);
                    _prefix = prefix;
                    _integration = false;
                    return;
                }
                catch (UnifiException ex) when (ex.Kind == UnifiErrorKind.NotFound || ex.Kind == UnifiErrorKind.Unreachable)
                {
                    last = ex;
                }
            }

            throw last ?? new UnifiException(UnifiErrorKind.Unreachable, "The UniFi console could not be reached.");
        }

        private async Task<IReadOnlyList<UnifiSite>> ReadSitesAsync(CancellationToken ct)
        {
            if (_integration)
            {
                return (await GetPagedAsync(_prefix + "integration/v1/sites", ct).ConfigureAwait(false)).Select(UnifiParser.ParseSite).ToList();
            }

            Json sites = await SendAsync(HttpMethod.Get, _prefix + "api/self/sites", null, Auth.Session, ct).ConfigureAwait(false);
            return CheckLegacy(sites)["data"].Items.Select(UnifiParser.ParseLegacySite).ToList();
        }

        private async Task<UnifiSite> ResolveSiteAsync(CancellationToken ct)
        {
            IReadOnlyList<UnifiSite> sites = await ReadSitesAsync(ct).ConfigureAwait(false);
            if (sites.Count == 0) throw new UnifiException(UnifiErrorKind.NotFound, "The console reported no UniFi Network sites.");
            string? wanted = _options.Site?.Trim();
            if (string.IsNullOrEmpty(wanted))
            {
                return sites.Count == 1 ? sites[0] : sites.FirstOrDefault(s => s.Reference == "default") ?? sites[0];
            }

            UnifiSite? match = sites.FirstOrDefault(s => string.Equals(s.Id, wanted, StringComparison.OrdinalIgnoreCase))
                ?? sites.FirstOrDefault(s => string.Equals(s.Reference, wanted, StringComparison.OrdinalIgnoreCase))
                ?? sites.FirstOrDefault(s => string.Equals(s.Name, wanted, StringComparison.OrdinalIgnoreCase));
            return match ?? throw new UnifiException(UnifiErrorKind.NotFound,
                "The site \"" + wanted + "\" was not found. Sites on this console: " + string.Join(", ", sites.Select(s => s.Name)) + ".");
        }

        private async Task<List<Json>> GetPagedAsync(string path, CancellationToken ct)
        {
            var all = new List<Json>();
            int offset = 0;
            for (int page = 0; page < 100; page++)
            {
                string sep = path.Contains("?") ? "&" : "?";
                Json reply = await SendAsync(HttpMethod.Get, path + sep + "offset=" + offset.ToString(CultureInfo.InvariantCulture) + "&limit=" + PageSize.ToString(CultureInfo.InvariantCulture), null, Auth.Key, ct).ConfigureAwait(false);
                IReadOnlyList<Json> data = reply["data"].Items;
                all.AddRange(data);
                int total = reply["totalCount"].Int ?? all.Count;
                offset += data.Count;
                if (data.Count == 0 || offset >= total) break;
            }

            return all;
        }

        private async Task<(List<NetworkDevice> Devices, List<NetworkClient> Clients)?> TryReadLegacyAsync(CancellationToken ct)
        {
            if (_clock() < _legacyRetryAfter) return null;
            try
            {
                Json devices = await SendLegacyAsync(HttpMethod.Get, "stat/device", null, ct).ConfigureAwait(false);
                Json clients = await SendLegacyAsync(HttpMethod.Get, "stat/sta", null, ct).ConfigureAwait(false);
                PortDetailProblem = null;
                return (devices["data"].Items.Select(UnifiParser.ParseLegacyDevice).ToList(),
                        clients["data"].Items.Select(UnifiParser.ParseLegacyClient).ToList());
            }
            catch (UnifiException ex) when (_integration && (ex.Kind == UnifiErrorKind.Unreachable || ex.Kind == UnifiErrorKind.Timeout))
            {
                // The main API just answered, so this is a passing hiccup: skip port detail this round only.
                return null;
            }
            catch (UnifiException ex) when (_integration && ex.Kind != UnifiErrorKind.Certificate)
            {
                PortDetailSource = null;
                PortDetailProblem = _options.HasAccount
                    ? "Port detail could not be read with the local account: " + ex.Message
                    : "This UniFi version does not share port detail with an API key. Add a local UniFi account to match cameras to ports automatically.";
                _legacyRetryAfter = _clock() + LegacyRetry;
                return null;
            }
        }

        private async Task<Json> SendLegacyAsync(HttpMethod method, string relative, Json? body, CancellationToken ct)
        {
            string path = _prefix + "api/s/" + Uri.EscapeDataString(_site!.Reference) + "/" + relative;

            if (_options.HasApiKey && !_legacyKeyRejected)
            {
                try
                {
                    Json r = CheckLegacy(await SendAsync(method, path, body, Auth.Key, ct).ConfigureAwait(false));
                    PortDetailSource = "API Key";
                    return r;
                }
                catch (UnifiException ex) when (ex.Kind == UnifiErrorKind.SignIn)
                {
                    _legacyKeyRejected = true;
                }
            }

            if (!_options.HasAccount)
            {
                throw new UnifiException(UnifiErrorKind.SignIn, "This action needs a local UniFi account on this UniFi version.");
            }

            await EnsureSessionAsync(ct).ConfigureAwait(false);
            try
            {
                Json r = CheckLegacy(await SendAsync(method, path, body, Auth.Session, ct).ConfigureAwait(false));
                PortDetailSource = "Local Account";
                return r;
            }
            catch (UnifiException ex) when (ex.Kind == UnifiErrorKind.SignIn)
            {
                // The session expired; sign in once more.
                _sessionValid = false;
                await EnsureSessionAsync(ct).ConfigureAwait(false);
                Json r = CheckLegacy(await SendAsync(method, path, body, Auth.Session, ct).ConfigureAwait(false));
                PortDetailSource = "Local Account";
                return r;
            }
        }

        private static Json CheckLegacy(Json reply)
        {
            Json meta = reply["meta"];
            if (meta["rc"].Text == "error")
            {
                string msg = meta["msg"].Text ?? "error";
                bool signIn = msg.IndexOf("LoginRequired", StringComparison.OrdinalIgnoreCase) >= 0 || msg.IndexOf("NoPermission", StringComparison.OrdinalIgnoreCase) >= 0;
                throw new UnifiException(signIn ? UnifiErrorKind.SignIn : UnifiErrorKind.Protocol,
                    signIn ? "The UniFi account does not have permission for this." : "UniFi refused the request (" + msg + ").");
            }

            return reply;
        }

        private async Task EnsureSessionAsync(CancellationToken ct)
        {
            await _signInLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (_sessionValid) return;
                if (_clock() < _signInRetryAfter)
                {
                    throw new UnifiException(UnifiErrorKind.SignIn, _signInError ?? "Signing in to UniFi failed recently; waiting before trying again.");
                }

                lock (_cookieLock) _cookies.Clear();
                _csrf = null;
                Json body = Json.Obj().Set("username", _options.Username).Set("password", _options.Password);
                string path;
                if (Platform == UnifiPlatform.UnifiOs)
                {
                    body.Set("rememberMe", false).Set("token", string.Empty);
                    path = "api/auth/login";
                }
                else
                {
                    body.Set("remember", false);
                    path = "api/login";
                }

                try
                {
                    await SendAsync(HttpMethod.Post, path, body, Auth.None, ct).ConfigureAwait(false);
                    _sessionValid = true;
                    _signInError = null;
                }
                catch (UnifiException ex) when (ex.Kind != UnifiErrorKind.Unreachable && ex.Kind != UnifiErrorKind.Timeout && ex.Kind != UnifiErrorKind.Certificate && ex.Kind != UnifiErrorKind.NotFound)
                {
                    // Wait before trying again, whatever the reason, so the plugin never hammers the sign-in page or
                    // locks the account. (NotFound means this is not the sign-in path for this kind of console.)
                    _signInError = ex.Kind == UnifiErrorKind.RateLimited
                        ? "UniFi is limiting sign-in attempts. The plugin will try again in a few minutes."
                        : "The local UniFi account was refused. Check the user name and password, and that the account does not use two-step verification.";
                    _signInRetryAfter = _clock() + SignInRetry;
                    throw new UnifiException(UnifiErrorKind.SignIn, _signInError, ex.Status, ex);
                }
            }
            finally
            {
                _signInLock.Release();
            }
        }

        private enum Auth
        {
            None,
            Key,
            Session,
        }

        private async Task<Json> SendAsync(HttpMethod method, string path, Json? body, Auth auth, CancellationToken ct)
        {
            using var request = new HttpRequestMessage(method, new Uri(_root, path));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            if (auth == Auth.Key && _options.HasApiKey) request.Headers.TryAddWithoutValidation("X-API-KEY", _options.ApiKey!.Trim());
            if (auth == Auth.Session || auth == Auth.None)
            {
                string? cookie;
                lock (_cookieLock) cookie = _cookies.Count == 0 ? null : string.Join("; ", _cookies.Select(c => c.Key + "=" + c.Value));
                if (cookie != null) request.Headers.TryAddWithoutValidation("Cookie", cookie);
                if (method != HttpMethod.Get && _csrf != null) request.Headers.TryAddWithoutValidation("X-CSRF-Token", _csrf);
            }

            if (body != null) request.Content = new StringContent(body.ToString(), Encoding.UTF8, "application/json");

            HttpResponseMessage response;
            _pin.Reset();
            try
            {
                response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new UnifiException(UnifiErrorKind.Timeout,
                    "The UniFi console did not answer within " + ((int)_options.Timeout.TotalSeconds).ToString(CultureInfo.InvariantCulture) + " seconds.");
            }
            catch (HttpRequestException ex)
            {
                if (_pin.Rejected && LastCertificate != null)
                {
                    throw new UnifiException(UnifiErrorKind.Certificate,
                        "The console's certificate is not trusted by Windows. Check the fingerprint and choose to trust it.", null, ex)
                    { Certificate = LastCertificate };
                }

                throw new UnifiException(UnifiErrorKind.Unreachable, "The UniFi console at " + _root.Host + " could not be reached (" + Innermost(ex).Message.TrimEnd('.') + ").", null, ex);
            }

            using (response)
            {
                CaptureSession(response);
                string text = response.Content == null ? string.Empty : await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                int status = (int)response.StatusCode;
                if (status >= 200 && status < 300)
                {
                    if (string.IsNullOrWhiteSpace(text)) return Json.Null;
                    try
                    {
                        return Json.Parse(text);
                    }
                    catch (FormatException ex)
                    {
                        throw new UnifiException(UnifiErrorKind.Protocol, "The console sent a reply that is not JSON. Is this a UniFi console?", status, ex);
                    }
                }

                string detail = ErrorDetail(text);
                switch (status)
                {
                    case 401:
                    case 403:
                        throw new UnifiException(UnifiErrorKind.SignIn,
                            auth == Auth.Key ? "The API key was refused. Create a new key in UniFi Network under Settings, Control Plane, Integrations." : "UniFi refused the sign-in." + detail, status);
                    case 404:
                        throw new UnifiException(UnifiErrorKind.NotFound, "Not found." + detail, status);
                    case 429:
                        throw new UnifiException(UnifiErrorKind.RateLimited, "UniFi is limiting requests. Try again shortly.", status);
                    default:
                        if (status >= 300 && status < 400)
                        {
                            throw new UnifiException(UnifiErrorKind.NotFound, "The console redirected the request; this is not the UniFi Network API.", status);
                        }

                        if (status >= 500) throw new UnifiException(UnifiErrorKind.Server, "The UniFi console reported an error (" + status.ToString(CultureInfo.InvariantCulture) + ")." + detail, status);
                        throw new UnifiException(UnifiErrorKind.Protocol, "UniFi refused the request (" + status.ToString(CultureInfo.InvariantCulture) + ")." + detail, status);
                }
            }
        }

        private void CaptureSession(HttpResponseMessage response)
        {
            if (response.Headers.TryGetValues("X-Updated-CSRF-Token", out IEnumerable<string>? updated)) _csrf = updated.FirstOrDefault() ?? _csrf;
            else if (response.Headers.TryGetValues("X-CSRF-Token", out IEnumerable<string>? csrf)) _csrf = csrf.FirstOrDefault() ?? _csrf;

            if (!response.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? setCookies)) return;
            lock (_cookieLock)
            {
                foreach (string header in setCookies)
                {
                    string pair = header.Split(';')[0];
                    int eq = pair.IndexOf('=');
                    if (eq <= 0) continue;
                    string name = pair.Substring(0, eq).Trim();
                    string value = pair.Substring(eq + 1).Trim();
                    if (value.Length == 0) _cookies.Remove(name);
                    else _cookies[name] = value;
                    if (name == "csrf_token" && value.Length > 0) _csrf = value;
                }
            }
        }

        private static string ErrorDetail(string body)
        {
            if (string.IsNullOrWhiteSpace(body)) return string.Empty;
            try
            {
                Json j = Json.Parse(body);
                string? msg = j["message"].Text ?? j["meta"]["msg"].Text ?? j["error"]["message"].Text;
                return string.IsNullOrWhiteSpace(msg) ? string.Empty : " " + msg!.Trim().TrimEnd('.') + ".";
            }
            catch (FormatException)
            {
                return string.Empty;
            }
        }

        private static Exception Innermost(Exception ex)
        {
            while (ex.InnerException != null) ex = ex.InnerException;
            return ex;
        }

        private static List<NetworkClient> MergeClients(List<NetworkClient> integration, List<NetworkClient>? legacy, IReadOnlyList<NetworkDevice> devices)
        {
            var byId = devices.Where(d => d.Id.Length > 0).GroupBy(d => d.Id).ToDictionary(g => g.Key, g => g.First());
            var byMac = devices.Where(d => d.Mac.Length > 0).GroupBy(d => d.Mac).ToDictionary(g => g.Key, g => g.First());
            var result = new Dictionary<string, NetworkClient>(StringComparer.Ordinal);

            foreach (NetworkClient c in integration)
            {
                if (c.Mac.Length == 0) continue;
                string? switchMac = c.SwitchId != null && byId.TryGetValue(c.SwitchId, out var sw) ? sw.Mac : null;
                result[c.Mac] = c with { SwitchMac = switchMac };
            }

            if (legacy != null)
            {
                foreach (NetworkClient l in legacy)
                {
                    if (l.Mac.Length == 0) continue;
                    string? switchId = l.SwitchMac != null && byMac.TryGetValue(l.SwitchMac, out var sw) ? sw.Id : null;
                    if (result.TryGetValue(l.Mac, out NetworkClient? existing))
                    {
                        result[l.Mac] = existing with
                        {
                            Ip = existing.Ip ?? l.Ip,
                            Name = existing.Name == existing.Mac ? l.Name : existing.Name,
                            SwitchMac = l.SwitchMac ?? existing.SwitchMac,
                            SwitchId = switchId ?? existing.SwitchId,
                            Port = l.Port,
                            Wired = existing.Wired || l.Wired,
                            Vendor = l.Vendor,
                        };
                    }
                    else
                    {
                        result[l.Mac] = l with { SwitchId = switchId };
                    }
                }
            }

            return result.Values.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }
}
