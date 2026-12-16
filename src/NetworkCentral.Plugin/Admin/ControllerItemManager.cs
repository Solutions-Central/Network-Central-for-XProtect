using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using VideoOS.Platform;
using VideoOS.Platform.Admin;
using VideoOS.Platform.Data;
using NetworkCentral.Core;
using NetworkCentral.Core.Protocol;
using NetworkCentral.Core.Service;
using NetworkCentral.Plugin.Server;

namespace NetworkCentral.Plugin.Admin
{
    /// <summary>
    /// Network controllers in the Management Client, under Devices. Each controller is one item; its settings live in
    /// the item's properties, with secrets encrypted for the Event Server. Also lists the events the plugin
    /// raises, so rules and alarm definitions can use them.
    /// </summary>
    internal sealed class ControllerItemManager : ItemManager
    {
        private readonly Guid _kind;
        private ControllerAdminControl? _control;

        public ControllerItemManager(Guid kind)
        {
            _kind = kind;
        }

        public override void Init()
        {
        }

        public override void Close()
        {
        }

        public override UserControl GenerateDetailUserControl()
        {
            _control = new ControllerAdminControl();
            _control.ConfigurationChangedByUser += ConfigurationChangedByUserHandler;
            return _control;
        }

        public override void ReleaseUserControl()
        {
            if (_control == null) return;
            _control.ConfigurationChangedByUser -= ConfigurationChangedByUserHandler;
            _control.Dispose();
            _control = null;
        }

        public override void FillUserControl(Item item)
        {
            CurrentItem = item;
            _control?.Fill(item);
        }

        public override void ClearUserControl()
        {
            CurrentItem = null;
            _control?.Clear();
        }

        public override bool ValidateAndSaveUserControl()
        {
            if (CurrentItem == null || _control == null) return true;
            if (!_control.TrySave(CurrentItem, out string? error))
            {
                MessageBox.Show(error, ProductInfo.PluginName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }

            Configuration.Instance.SaveItemConfiguration(Ids.Plugin, CurrentItem);
            return true;
        }

        public override string GetItemName() => _control?.ItemName ?? CurrentItem?.Name ?? string.Empty;

        public override void SetItemName(string name)
        {
            if (CurrentItem != null) CurrentItem.Name = name;
            _control?.SetItemName(name);
        }

        public override List<Item> GetItems() => Configuration.Instance.GetItemConfigurations(Ids.Plugin, null, _kind) ?? new List<Item>();

        public override List<Item> GetItems(Item parentItem) => GetItems();

        public override Item GetItem(FQID fqid) => Configuration.Instance.GetItemConfiguration(Ids.Plugin, _kind, fqid.ObjectId);

        public override Item CreateItem(Item parentItem, FQID suggestedFQID)
        {
            var item = new Item(suggestedFQID, "Network Controller");
            ControllerProperties.ApplyDefaults(item.Properties);
            Configuration.Instance.SaveItemConfiguration(Ids.Plugin, item);
            CurrentItem = item;
            return item;
        }

        public override void DeleteItem(Item item)
        {
            if (item != null) Configuration.Instance.DeleteItemConfiguration(Ids.Plugin, item);
        }

        public override Collection<EventGroup> GetKnownEventGroups(CultureInfo culture) =>
            new Collection<EventGroup> { new EventGroup { ID = Ids.EventGroup, Name = ProductInfo.PluginName } };

        public override Collection<EventType> GetKnownEventTypes(CultureInfo culture) =>
            new Collection<EventType>(EventCatalog.All.Select(e => new EventType
            {
                ID = e.Id,
                Message = e.Name,
                GroupID = Ids.EventGroup,
                SourceKinds = new List<Guid> { e.CameraSource ? Kind.Camera : _kind },
                DefaultSourceKind = e.CameraSource ? Kind.Camera : _kind,
            }).ToList());

        /// <summary>Asked by the Event Server, for Smart Map and system status.</summary>
        public override OperationalState GetOperationalState(Item item)
        {
            NetworkService? service = EventServerPlugin.Current;
            ControllerView? console = service?.View.Controllers.FirstOrDefault(c => c.Id == item.FQID.ObjectId);
            if (console == null) return OperationalState.Ok;
            return console.Status == ControllerStatus.Problem ? OperationalState.Error : console.Status == ControllerStatus.Connecting ? OperationalState.Warning : OperationalState.Ok;
        }
    }
}
