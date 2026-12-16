using System;
using System.Collections.Generic;
using System.Drawing;
using VideoOS.Platform;
using VideoOS.Platform.Admin;
using VideoOS.Platform.Background;
using VideoOS.Platform.Client;
using NetworkCentral.Core;
using NetworkCentral.Plugin.Admin;
using NetworkCentral.Plugin.Client;
using NetworkCentral.Plugin.Server;
using NetworkCentral.Plugin.Vendors;

namespace NetworkCentral.Plugin
{
    /// <summary>
    /// The entry point XProtect looks for. It declares what the plugin adds in each environment; the work
    /// happens in the classes it lists.
    /// </summary>
    public class NetworkCentralPluginDefinition : PluginDefinition
    {
        private readonly List<ItemNode> _itemNodes = new List<ItemNode>();
        private readonly List<BackgroundPlugin> _background = new List<BackgroundPlugin>();
        private readonly List<WorkSpacePlugin> _workSpaces = new List<WorkSpacePlugin>();
        private readonly List<ViewItemPlugin> _viewItems = new List<ViewItemPlugin>();
        private readonly List<ViewItemToolbarPlugin> _toolbars = new List<ViewItemToolbarPlugin>();
        private Image? _icon;

        public override Guid Id => Ids.Plugin;

        public override string Name => ProductInfo.PluginName;

        public override string Manufacturer => ProductInfo.Manufacturer;

        public override string VersionString => typeof(NetworkCentralPluginDefinition).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

        public override Image Icon => _icon ??= PluginIcons.Network(16);

        public override List<ItemNode> ItemNodes => _itemNodes;

        public override List<BackgroundPlugin> BackgroundPlugins => _background;

        public override List<WorkSpacePlugin> WorkSpacePlugins => _workSpaces;

        public override List<ViewItemPlugin> ViewItemPlugins => _viewItems;

        public override List<ViewItemToolbarPlugin> ViewItemToolbarPlugins => _toolbars;

        public override void Init()
        {
            try
            {
                // Every environment needs the manufacturers and the item definition: the Management Client to edit
                // controllers, the Event Server to read them and know the plugin's events, the Smart Client to check
                // role permissions.
                VendorCatalog.RegisterAll();
                Image icon = PluginIcons.Network(16);
                _itemNodes.Add(new ItemNode(
                    Ids.ControllerKind,
                    Guid.Empty,
                    "Network Controller",
                    icon,
                    ProductInfo.PluginName,
                    icon,
                    Category.Text,
                    true,
                    ItemsAllowed.Many,
                    new ControllerItemManager(Ids.ControllerKind),
                    null,
                    new List<SecurityAction>
                    {
                        new SecurityAction(Ids.ActionRead, "Read"),
                        new SecurityAction(Ids.ActionWrite, "Edit"),
                        new SecurityAction(Ids.ActionPowerCycle, "Power Cycle Ports"),
                    },
                    null,
                    null,
                    PlacementHint.Devices));

                switch (EnvironmentManager.Instance.EnvironmentType)
                {
                    case EnvironmentType.Service:
                        _background.Add(new EventServerPlugin());
                        break;
                    case EnvironmentType.SmartClient:
                        _viewItems.Add(new NetworkViewItemPlugin());
                        _workSpaces.Add(new NetworkWorkSpacePlugin());
                        _toolbars.Add(new PowerCycleToolbarPlugin());
                        break;
                }
            }
            catch (Exception ex)
            {
                // A plugin must never take its host down.
                PluginLog.Error(nameof(NetworkCentralPluginDefinition), ex);
            }
        }

        public override void Close()
        {
            _itemNodes.Clear();
            _background.Clear();
            _workSpaces.Clear();
            _viewItems.Clear();
            _toolbars.Clear();
            ClientLink.Shutdown();
        }
    }
}
