using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using VideoOS.Platform;
using VideoOS.Platform.ConfigurationItems;
using VideoOS.Platform.Messaging;
using NetworkCentral.Core.Cameras;
using NetworkCentral.Core.Network;

namespace NetworkCentral.Plugin.Server
{
    /// <summary>
    /// XProtect as the recovery engine sees it: every piece of hardware with its cameras, address and MAC
    /// address (from the configuration API), and the current state of each camera and recording server
    /// (from the Event Server's state service).
    /// </summary>
    internal sealed class MipCameraSource : ICameraSource, IDisposable
    {
        private static readonly TimeSpan InventoryMaxAge = TimeSpan.FromMinutes(10);
        private static readonly TimeSpan StateInterval = TimeSpan.FromSeconds(15);

        /// <summary>States older than this are not trusted; every camera then counts as unknown, so nothing is acted on.</summary>
        private static readonly TimeSpan StateMaxAge = TimeSpan.FromMinutes(2);

        private readonly object _lock = new object();
        private readonly Dictionary<Guid, string?> _macs = new Dictionary<Guid, string?>();
        private readonly Dictionary<string, (string? Ip, DateTime At)> _dns = new Dictionary<string, (string?, DateTime)>(StringComparer.OrdinalIgnoreCase);
        private IReadOnlyList<XpHardware> _hardware = Array.Empty<XpHardware>();
        private Dictionary<Guid, CameraHealth> _states = new Dictionary<Guid, CameraHealth>();
        private HashSet<Guid> _downRecorders = new HashSet<Guid>();
        private DateTime _inventoryAt = DateTime.MinValue;
        private DateTime _statesAt = DateTime.MinValue;
        private DateTime _requestedAt = DateTime.MinValue;
        private volatile bool _inventoryDirty = true;
        private MessageCommunication? _messages;
        private object? _filter;

        public void Start()
        {
            ServerId serverId = EnvironmentManager.Instance.MasterSite.ServerId;
            MessageCommunicationManager.Start(serverId);
            _messages = MessageCommunicationManager.Get(serverId);
            _filter = _messages.RegisterCommunicationFilter(OnStates, new CommunicationIdFilter(MessageCommunication.ProvideCurrentStateResponse));
        }

        /// <summary>Called when XProtect's configuration changed, so new or renamed hardware is picked up.</summary>
        public void InvalidateInventory() => _inventoryDirty = true;

        public CameraInventory Read()
        {
            DateTime now = DateTime.UtcNow;
            if (_inventoryDirty || now - _inventoryAt > InventoryMaxAge) RefreshInventory();

            if (now - _requestedAt > StateInterval && _messages != null)
            {
                _requestedAt = now;
                try
                {
                    _messages.TransmitMessage(new Message(MessageCommunication.ProvideCurrentStateRequest), null, null, null);
                }
                catch (Exception ex)
                {
                    PluginLog.Error(nameof(MipCameraSource) + ".RequestStates", ex);
                }
            }

            lock (_lock)
            {
                bool fresh = now - _statesAt < StateMaxAge;
                return new CameraInventory
                {
                    Hardware = _hardware,
                    CameraStates = fresh ? new Dictionary<Guid, CameraHealth>(_states) : new Dictionary<Guid, CameraHealth>(),
                    UnavailableRecorders = fresh ? _downRecorders.ToList() : new List<Guid>(),
                };
            }
        }

        public void Dispose()
        {
            if (_messages != null && _filter != null)
            {
                try
                {
                    _messages.UnRegisterCommunicationFilter(_filter);
                }
                catch (Exception ex)
                {
                    PluginLog.Error(nameof(MipCameraSource) + ".Dispose", ex);
                }
            }
        }

        private object? OnStates(Message message, FQID destination, FQID sender)
        {
            try
            {
                if (!(message.Data is IEnumerable items)) return null;
                var states = new Dictionary<Guid, CameraHealth>();
                var down = new HashSet<Guid>();
                foreach (object o in items)
                {
                    if (!(o is ItemState s) || s.FQID == null) continue;
                    if (s.FQID.Kind == Kind.Camera) states[s.FQID.ObjectId] = XpStates.FromItemState(s.State);
                    else if (s.FQID.Kind == Kind.Server && XpStates.IsServerDown(s.State)) down.Add(s.FQID.ObjectId);
                }

                lock (_lock)
                {
                    _states = states;
                    _downRecorders = down;
                    _statesAt = DateTime.UtcNow;
                }
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(OnStates), ex);
            }

            return null;
        }

        private void RefreshInventory()
        {
            _inventoryDirty = false;
            try
            {
                var list = new List<XpHardware>();
                var management = new ManagementServer(EnvironmentManager.Instance.MasterSite.ServerId);
                foreach (RecordingServer rs in management.RecordingServerFolder.RecordingServers)
                {
                    Guid rsId = Guid.TryParse(rs.Id, out Guid r) ? r : Guid.Empty;
                    foreach (Hardware hw in rs.HardwareFolder.Hardwares)
                    {
                        if (!Guid.TryParse(hw.Id, out Guid hwId)) continue;
                        var cameras = hw.CameraFolder.Cameras
                            .Select(c => new XpCamera(Guid.TryParse(c.Id, out Guid cid) ? cid : Guid.Empty, Name(c.DisplayName, c.Name), c.Enabled))
                            .Where(c => c.Id != Guid.Empty)
                            .ToList();
                        if (cameras.Count == 0) continue;

                        // Reading driver settings is a round trip per hardware, so it happens once and is cached;
                        // never while holding the lock the state updates need.
                        string? mac;
                        bool known;
                        lock (_lock) known = _macs.TryGetValue(hwId, out mac);
                        if (!known)
                        {
                            mac = ReadMac(hw);
                            lock (_lock) _macs[hwId] = mac;
                        }

                        var item = new XpHardware
                        {
                            Id = hwId,
                            Name = Name(hw.DisplayName, hw.Name),
                            Model = hw.Model ?? string.Empty,
                            Address = hw.Address ?? string.Empty,
                            Mac = mac,
                            Enabled = hw.Enabled,
                            RecordingServerId = rsId,
                            RecordingServerName = Name(rs.DisplayName, rs.Name),
                            Cameras = cameras,
                        };
                        list.Add(item with { ResolvedIp = item.Ip == null ? Resolve(item.Host) : null });
                    }
                }

                lock (_lock)
                {
                    _hardware = list;
                    _inventoryAt = DateTime.UtcNow;
                }
            }
            catch (Exception ex)
            {
                // Keep the last good list; try again on the next read.
                _inventoryDirty = true;
                PluginLog.Error(nameof(RefreshInventory), ex);
            }
        }

        /// <summary>Most drivers report the device's MAC address as a hardware setting; its exact name varies.</summary>
        private static string? ReadMac(Hardware hw)
        {
            try
            {
                foreach (HardwareDriverSettings settings in hw.HardwareDriverSettingsFolder.HardwareDriverSettings)
                {
                    foreach (HardwareDriverSettingsChildItem child in settings.HardwareDriverSettingsChildItems)
                    {
                        foreach (string key in child.Properties.Keys)
                        {
                            if (key.IndexOf("MacAddress", StringComparison.OrdinalIgnoreCase) < 0 && key.IndexOf("MAC", StringComparison.Ordinal) < 0) continue;
                            string? value = Mac.Normalize(child.Properties.GetValue(key));
                            if (value != null) return value;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(ReadMac), ex);
            }

            return null;
        }

        private string? Resolve(string? host)
        {
            if (string.IsNullOrEmpty(host)) return null;
            lock (_lock)
            {
                if (_dns.TryGetValue(host!, out var cached) && DateTime.UtcNow - cached.At < TimeSpan.FromHours(1)) return cached.Ip;
            }

            string? ip = null;
            try
            {
                ip = Dns.GetHostAddresses(host).FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)?.ToString();
            }
            catch (Exception)
            {
                // Unknown names stay unresolved; the camera can still be matched by its MAC address.
            }

            lock (_lock) _dns[host!] = (ip, DateTime.UtcNow);
            return ip;
        }

        private static string Name(string? display, string? name) => !string.IsNullOrWhiteSpace(display) ? display! : name ?? string.Empty;
    }
}
