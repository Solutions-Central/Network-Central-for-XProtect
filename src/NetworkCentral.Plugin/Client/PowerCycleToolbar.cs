using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using VideoOS.Platform;
using VideoOS.Platform.Client;
using NetworkCentral.Core.Protocol;
using NetworkCentral.Ui.Views;

namespace NetworkCentral.Plugin.Client
{
    /// <summary>
    /// A Power Cycle button on every camera view in Live and Playback. It shows only for cameras on a PoE
    /// port the user may power cycle, and asks before doing anything.
    /// </summary>
    internal sealed class PowerCycleToolbarPlugin : ViewItemToolbarPlugin
    {
        public PowerCycleToolbarPlugin()
        {
            ViewItemToolbarPlaceDefinition.ViewItemIds = new List<Guid> { ViewAndLayoutItem.CameraBuiltinId };
            ViewItemToolbarPlaceDefinition.WorkSpaceIds = new List<Guid> { ClientControl.LiveBuildInWorkSpaceId, ClientControl.PlaybackBuildInWorkSpaceId };
            ViewItemToolbarPlaceDefinition.WorkSpaceStates = new List<WorkSpaceState> { WorkSpaceState.Normal };
        }

        public override Guid Id => Ids.Toolbar;

        public override string Name => "Power Cycle Camera";

        public override ToolbarPluginType ToolbarPluginType => ToolbarPluginType.Action;

        public override void Init()
        {
        }

        public override void Close()
        {
        }

        public override ViewItemToolbarPluginInstance GenerateViewItemToolbarPluginInstance() => new PowerCycleToolbarInstance();
    }

    internal sealed class PowerCycleToolbarInstance : ViewItemToolbarPluginInstance
    {
        private Guid _cameraId;
        private IDisposable? _subscription;

        public override void Init(Item viewItemInstance, Item window)
        {
            Title = "Power Cycle Camera";
            Tooltip = "Power Cycle Camera";
            IconSource = PluginIcons.PowerSource();
            Visible = false;
            try
            {
                if (viewItemInstance?.Properties != null && viewItemInstance.Properties.TryGetValue("CameraId", out string? id)) Guid.TryParse(id, out _cameraId);
                ClientLink link = ClientLink.Instance;
                link.ViewChanged += OnView;
                _subscription = link.Subscribe(fast: false);
                Update(link.View);
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(PowerCycleToolbarInstance), ex);
            }
        }

        public override void Activate()
        {
            NetworkView? view = ClientLink.Instance.View;
            DeviceView? device = view?.DeviceOfCamera(_cameraId);
            if (view == null || device == null) return;
            var dialog = new PowerCycleWindow(new ClientActions(), device, view.Switch(device.SwitchMac));
            Window? owner = Application.Current?.MainWindow;
            if (owner != null && owner.IsVisible) dialog.Owner = owner;
            else dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            dialog.Show();
        }

        public override void Close()
        {
            ClientLink.Instance.ViewChanged -= OnView;
            _subscription?.Dispose();
            _subscription = null;
        }

        private void OnView(object? sender, NetworkView view)
        {
            Application app = Application.Current;
            if (app == null) return;
            app.Dispatcher.BeginInvoke(new Action(() => Update(view)));
        }

        private void Update(NetworkView? view)
        {
            DeviceView? device = view?.DeviceOfCamera(_cameraId);
            bool show = device != null && device.Port != null && Permissions.MayPowerCycle(device.ControllerId);
            Visible = show;
            if (!show) return;
            Enabled = device!.CanPowerCycle;
            Tooltip = device.CanPowerCycle
                ? "Power Cycle Port " + device.Port!.Value.ToString(CultureInfo.InvariantCulture) + " on " + device.SwitchName
                : device.CannotPowerCycle ?? "Power Cycle Camera";
        }
    }
}
