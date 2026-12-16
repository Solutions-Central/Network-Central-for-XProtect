using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Threading;
using VideoOS.Platform.Client;
using VideoOS.Platform.UI.Controls;
using NetworkCentral.Core;
using NetworkCentral.Core.Protocol;
using NetworkCentral.Core.Storage;
using NetworkCentral.Ui.ViewModels;
using NetworkCentral.Ui.Views;

namespace NetworkCentral.Plugin.Client
{
    /// <summary>Adds the "Network" tab to the Smart Client, filled by one full-size view item.</summary>
    internal sealed class NetworkWorkSpacePlugin : WorkSpacePlugin
    {
        public override Guid Id => Ids.WorkSpace;

        public override string Name => ProductInfo.TabName;

        public override bool IsSetupStateSupported => false;

        public override void Init()
        {
            LoadProperties(true);
            ViewAndLayoutItem.Layout = new[] { new Rectangle(0, 0, 1000, 1000) };
            ViewAndLayoutItem.Name = Name;
            ViewAndLayoutItem.InsertViewItemPlugin(0, new NetworkViewItemPlugin(), new Dictionary<string, string>());
        }

        public override void Close()
        {
        }
    }

    internal sealed class NetworkViewItemPlugin : ViewItemPlugin
    {
        public override Guid Id => Ids.ViewItem;

        public override string Name => ProductInfo.TabName;

        /// <summary>The tab's content is not something operators add to their own views.</summary>
        public override bool HideSetupItem => true;

        public override ViewItemManager GenerateViewItemManager() => new NetworkViewItemManager();

        public override void Init()
        {
        }

        public override void Close()
        {
        }
    }

    internal sealed class NetworkViewItemManager : ViewItemManager
    {
        public NetworkViewItemManager() : base(nameof(NetworkViewItemManager))
        {
        }

        public override ViewItemWpfUserControl GenerateViewItemWpfUserControl() => new NetworkViewItemControl();
    }

    /// <summary>The control XProtect places in the tab. It hosts the shell from NetworkCentral.Ui and keeps it fed.</summary>
    internal sealed class NetworkViewItemControl : ViewItemWpfUserControl
    {
        private readonly NetworkShell _shell = CreateShell();
        private readonly DispatcherTimer _patience;
        private IDisposable? _subscription;

        /// <summary>
        /// Column widths are remembered per Windows user, in %LocalAppData%\NetworkCentral\layout.txt (copied once
        /// from %LocalAppData%\XpUnifi, the folder's earlier name).
        /// </summary>
        private static NetworkShell CreateShell()
        {
            if (ColumnLayout.FilePath == null)
            {
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string folder = System.IO.Path.Combine(local, ProductInfo.DataFolderName);
                try
                {
                    FolderMigration.CopyOnce(System.IO.Path.Combine(local, ProductInfo.LegacyFolderName), folder);
                }
                catch (Exception ex)
                {
                    PluginLog.Error(nameof(CreateShell), ex);
                }

                ColumnLayout.FilePath = System.IO.Path.Combine(folder, "layout.txt");
            }

            return new NetworkShell(new ClientActions());
        }

        public NetworkViewItemControl()
        {
            Content = _shell;
            _patience = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
            _patience.Tick += (s, e) =>
            {
                _patience.Stop();
                if (ClientLink.Instance.View == null)
                {
                    _shell.ShowWaiting("The Event Server has not answered. Check that Network Central is installed on the Event Server, "
                        + "and that the Event Server was restarted after it was installed.");
                }
            };
        }

        public override bool Maximizable => false;

        public override bool Selectable => false;

        public override bool ShowToolbar => false;

        public override void Init()
        {
            try
            {
                ClientLink link = ClientLink.Instance;
                link.ViewChanged += OnView;
                _subscription = link.Subscribe(fast: true);
                if (link.View != null) _shell.Show(link.View);
                else _patience.Start();
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(NetworkViewItemControl), ex);
            }
        }

        public override void Close()
        {
            _patience.Stop();
            ClientLink.Instance.ViewChanged -= OnView;
            _subscription?.Dispose();
            _subscription = null;
        }

        private void OnView(object? sender, NetworkView view) => _shell.Show(view);
    }
}
