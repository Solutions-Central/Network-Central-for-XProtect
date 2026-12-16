using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using VideoOS.Platform;
using VideoOS.Platform.Background;
using VideoOS.Platform.Messaging;
using NetworkCentral.Core.Protocol;
using NetworkCentral.Core.Service;
using NetworkCentral.Core.Network;
using NetworkCentral.Core.Vendors;

namespace NetworkCentral.Plugin.Server
{
    /// <summary>
    /// Runs inside the XProtect Event Server for as long as it runs. It is the only part that talks to UniFi,
    /// so there is one connection per console however many clients are open, and recovery keeps working
    /// when nobody is signed in.
    /// </summary>
    internal sealed class EventServerPlugin : BackgroundPlugin
    {
        private ServerKeyStore? _keys;
        private MipCameraSource? _cameras;
        private NetworkService? _service;
        private NetworkServiceHost? _host;
        private MessageServer? _messages;
        private object? _configReceiver;
        private Timer? _reloadTimer;
        private Dictionary<Guid, ControllerStatus> _lastStatus = new Dictionary<Guid, ControllerStatus>();

        public override Guid Id => Ids.EventServerPlugin;

        public override string Name => "Network Central Service";

        public override List<EnvironmentType> TargetEnvironments => new List<EnvironmentType> { EnvironmentType.Service };

        /// <summary>The running service, for the item manager's status answers. Null outside the Event Server.</summary>
        public static NetworkService? Current { get; private set; }

        public override void Init()
        {
            try
            {
                _keys = ServerKeyStore.LoadOrCreate();
                _keys.Publish();

                _cameras = new MipCameraSource();
                _cameras.Start();
                // Each controller is opened by its manufacturer. A controller whose manufacturer is missing has a
                // Problem and is never connected (ControllerProperties.Read).
                _service = new NetworkService(_cameras, Connect, new MipEventSink(), null, DataFolder.Path);
                _service.Changed += OnServiceChanged;
                _service.Configure(LoadControllers());
                Current = _service;

                _host = new NetworkServiceHost(_service, (where, ex) => PluginLog.Error("Loop." + where, ex));
                _host.Start();

                _messages = new MessageServer(_service, _keys);
                _messages.Start();

                // Reload when an administrator saves settings or changes hardware. Several changes often arrive
                // together, so wait a moment and reload once.
                _reloadTimer = new Timer(_ => Reload(), null, Timeout.Infinite, Timeout.Infinite);
                _configReceiver = EnvironmentManager.Instance.RegisterReceiver(OnConfigurationChanged, new MessageIdFilter(MessageId.Server.ConfigurationChangedIndication));
                PluginLog.Info(nameof(EventServerPlugin), "Started.");
            }
            catch (Exception ex)
            {
                // Never take the Event Server down with the plugin.
                PluginLog.Error(nameof(Init), ex);
            }
        }

        public override void Close()
        {
            try
            {
                if (_configReceiver != null) EnvironmentManager.Instance.UnRegisterReceiver(_configReceiver);
                _reloadTimer?.Dispose();
                _messages?.Dispose();
                _host?.Stop();
                _service?.Dispose();
                _cameras?.Dispose();
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(Close), ex);
            }
            finally
            {
                Current = null;
            }
        }

        private object? OnConfigurationChanged(Message message, FQID destination, FQID sender)
        {
            _cameras?.InvalidateInventory();
            _reloadTimer?.Change(TimeSpan.FromSeconds(3), Timeout.InfiniteTimeSpan);
            return null;
        }

        private void Reload()
        {
            try
            {
                Configuration.Instance.RefreshConfiguration(Ids.ControllerKind);
                _service?.Configure(LoadControllers());
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(Reload), ex);
            }
        }

        private static INetworkSource Connect(ControllerConfig config) =>
            NetworkVendors.Find(config.Vendor)?.Connect(config.Settings)
                ?? throw new NetworkSourceException("This controller's manufacturer (" + config.Vendor + ") is not supported by this version of Network Central.");

        private List<ControllerConfig> LoadControllers()
        {
            var list = new List<ControllerConfig>();
            foreach (Item item in Configuration.Instance.GetItemConfigurations(Ids.Plugin, null, Ids.ControllerKind) ?? new List<Item>())
            {
                ServerKeyStore keys = _keys!;
                list.Add(ControllerProperties.Read(item.FQID.ObjectId, item.Name, item.Properties, keys.Decrypt));
            }

            return list;
        }

        /// <summary>Keeps Smart Map and the Management Client's status in step with each console.</summary>
        private void OnServiceChanged(object? sender, EventArgs e)
        {
            NetworkService? service = _service;
            if (service == null) return;
            var now = service.View.Controllers.ToDictionary(c => c.Id, c => c.Status);
            foreach (var pair in now)
            {
                if (_lastStatus.TryGetValue(pair.Key, out ControllerStatus old) && old == pair.Value) continue;
                try
                {
                    Item? item = Configuration.Instance.GetItemConfiguration(Ids.Plugin, Ids.ControllerKind, pair.Key);
                    if (item != null) EventServerControl.Instance.ItemStatusChanged(item);
                }
                catch (Exception ex)
                {
                    PluginLog.Error(nameof(OnServiceChanged), ex);
                }
            }

            _lastStatus = now;
        }
    }
}
