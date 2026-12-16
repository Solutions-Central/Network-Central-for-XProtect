using System;
using System.Collections.Generic;
using System.Windows.Forms;
using NetworkCentral.Core.Protocol;
using NetworkCentral.Core.Vendors;
using NetworkCentral.Plugin.Vendors.Unifi;
using NetworkCentral.Vendors.Unifi;
using VideoOS.Platform;

namespace NetworkCentral.Plugin.Vendors
{
    /// <summary>
    /// Every manufacturer this build supports: its <see cref="INetworkVendor"/> (reading the network, power
    /// cycling) and its Management Client panel for connection settings. Adding a manufacturer means one line in
    /// each of the two methods below.
    /// </summary>
    internal static class VendorCatalog
    {
        private static readonly object Gate = new object();
        private static bool _registered;

        /// <summary>Makes every manufacturer known to Core. Called when the plugin loads, in every XProtect application.</summary>
        public static void RegisterAll()
        {
            lock (Gate)
            {
                if (_registered) return;
                NetworkVendors.Register(new UnifiVendor());
                _registered = true;
            }
        }

        /// <summary>The Management Client panel for a manufacturer's connection settings, or null when this build has none.</summary>
        public static IConnectionPanel? CreatePanel(string vendorId, ConnectionContext context)
        {
            RegisterAll();
            if (string.Equals(vendorId, UnifiVendor.VendorId, StringComparison.OrdinalIgnoreCase)) return new UnifiConnectionPanel(context);
            return null;
        }
    }

    /// <summary>
    /// The part of a controller's settings page that belongs to its manufacturer: how to reach the controller and
    /// sign in, and a connection test. The page around it (name, manufacturer, automatic recovery, cameras) is
    /// the same for every manufacturer.
    /// </summary>
    internal interface IConnectionPanel : IDisposable
    {
        /// <summary>The panel's controls. The page lays them out under Name and Manufacturer.</summary>
        Control View { get; }

        /// <summary>Raised when the administrator changes a setting, so the Management Client offers Save.</summary>
        event EventHandler? Changed;

        /// <summary>Shows a controller item's saved settings. Secrets are never shown: only whether one is saved.</summary>
        void Fill(Item item);

        /// <summary>
        /// Checks the settings and writes them to the item's properties. <c>encrypt</c> encrypts a secret for the
        /// Event Server and returns null when the Event Server's key cannot be had. Returns false with a message
        /// for the administrator when something is missing; nothing is written then.
        /// </summary>
        bool TrySave(IDictionary<string, string> properties, Func<string, string?> encrypt, out string error);

        /// <summary>The page is closing or showing another item: stop any connection test.</summary>
        void Clear();
    }

    /// <summary>What a connection panel may ask of the page around it.</summary>
    internal sealed class ConnectionContext
    {
        private readonly Func<ControllerView?> _serverReport;

        public ConnectionContext(Func<ControllerView?> serverReport)
        {
            _serverReport = serverReport;
        }

        /// <summary>What the Event Server last reported about this controller, or null when it has not yet.</summary>
        public ControllerView? ServerReport() => _serverReport();
    }
}
